using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.UseCases.Safety;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers;

/// <summary>
/// An <see cref="IChatClient"/> over the OpenAI chat-completions API (<c>POST {endpoint}/chat/completions</c>), for the
/// <c>openai</c> and <c>openai-compatible</c> kinds: text messages, streaming (server-sent events, with the usage in the last
/// event), structured output (<c>response_format</c> <c>json_schema</c>), temperature and the output limit. Written against the
/// wire format and not a vendor SDK, so the module carries no extra assembly (an SDK is one more thing that can keep the module's
/// load context alive) and any compatible server works.
/// <para><c>azure-openai</c> (<paramref name="azureApiVersion"/> set): the same wire format at
/// <c>POST {endpoint}/openai/deployments/{deployment}/chat/completions?api-version=...</c>, where the deployment is <paramref name="model"/>,
/// the key goes in the <c>api-key</c> header and the output limit is <c>max_tokens</c>.</para>
/// <para>The key is sent as a bearer token (Azure: <c>api-key</c>) and is never logged or put into an error. A failed call throws with the status and the
/// provider's error type and code only: the provider's message can quote part of the key.</para>
/// </summary>
public sealed class OpenAiChatClient(HttpClient http, string endpoint, string model, string apiKey, bool newTokenLimit, string? azureApiVersion = null)
    : IChatClient
{
    public const string DefaultEndpoint = "https://api.openai.com/v1";

    private readonly Uri _url = new(azureApiVersion is null
        ? Normalize(endpoint) + "/chat/completions"
        : AzureUrl(endpoint, model, azureApiVersion));

    /// <summary>
    /// An Azure OpenAI deployment's chat-completions address. The endpoint is the resource's
    /// (<c>https://name.openai.azure.com</c>); a trailing <c>/openai</c> is accepted too.
    /// </summary>
    public static string AzureUrl(string endpoint, string deployment, string apiVersion)
    {
        var root = (endpoint ?? "").Trim().TrimEnd('/');
        if (root.EndsWith("/openai", StringComparison.OrdinalIgnoreCase)) root = root[..^"/openai".Length];
        return $"{root}/openai/deployments/{Uri.EscapeDataString(deployment)}/chat/completions?api-version={Uri.EscapeDataString(apiVersion)}";
    }

    /// <summary>The base address with no trailing slash; empty means OpenAI's own.</summary>
    public static string Normalize(string? endpoint) => string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim().TrimEnd('/');

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(Body(messages, options, stream: false), cancellationToken);
        var json = await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken) as JsonObject
                   ?? throw new HttpRequestException("The provider's answer was not a JSON object.");
        var text = First(json["choices"])?["message"]?["content"]?.GetValue<string>() ?? "";
        var result = new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { ModelId = json["model"]?.GetValue<string>() ?? model };
        if (UsageOf(json["usage"]) is { } usage) result.Usage = usage;
        return result;
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(Body(messages, options, stream: true), cancellationToken);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken), Encoding.UTF8);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line[5..].Trim();
            if (data.Length == 0) continue;
            if (data == "[DONE]") yield break;

            JsonObject? chunk;
            try { chunk = JsonNode.Parse(data) as JsonObject; }
            catch (JsonException) { continue; }
            if (chunk is null) continue;

            var update = new ChatResponseUpdate(ChatRole.Assistant, First(chunk["choices"])?["delta"]?["content"]?.GetValue<string>() ?? "")
            {
                ModelId = chunk["model"]?.GetValue<string>() ?? model
            };
            if (UsageOf(chunk["usage"]) is { } usage) update.Contents.Add(new UsageContent(usage));
            if (update.Text.Length > 0 || update.Contents.OfType<UsageContent>().Any()) yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() => http.Dispose();

    private async Task<HttpResponseMessage> SendAsync(JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        if (azureApiVersion is null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        else request.Headers.Add("api-key", apiKey);
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode) return response;

        var detail = await ErrorDetailAsync(response, ct);
        var status = (int)response.StatusCode;
        response.Dispose();
        throw new HttpRequestException($"The provider answered {status}{detail}.", null, response.StatusCode);
    }

    /// <summary>The provider's error type and code (<c>invalid_request_error</c>, <c>invalid_api_key</c>), never its message.</summary>
    private static async Task<string> ErrorDetailAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            if (JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) is JsonObject { } root && root["error"] is JsonObject error)
            {
                var parts = new[] { error["type"], error["code"] }.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                    .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 60 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
                    .ToList();
                if (parts.Count > 0) return " (" + Redaction.Redact(string.Join(", ", parts)) + ")";
            }
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or IOException) { }

        return "";
    }

    private JsonObject Body(IEnumerable<ChatMessage> messages, ChatOptions? options, bool stream)
    {
        var list = new JsonArray();
        foreach (var message in messages)
        {
            var text = string.Concat(message.Contents.OfType<TextContent>().Select(c => c.Text));
            if (text.Length == 0) continue;
            list.Add(new JsonObject { ["role"] = RoleOf(message.Role), ["content"] = text });
        }

        var body = new JsonObject { ["model"] = options?.ModelId ?? model, ["messages"] = list, ["stream"] = stream };
        if (stream) body["stream_options"] = new JsonObject { ["include_usage"] = true };
        if (options?.Temperature is { } temperature) body["temperature"] = temperature;
        if (options?.MaxOutputTokens is { } max) body[newTokenLimit && azureApiVersion is null ? "max_completion_tokens" : "max_tokens"] = max;
        if (options?.ResponseFormat is ChatResponseFormatJson json)
            body["response_format"] = json.Schema is { } schema
                ? new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject
                    {
                        ["name"] = Safe(json.SchemaName ?? "answer"),
                        ["schema"] = JsonNode.Parse(schema.GetRawText()),
                        ["strict"] = false
                    }
                }
                : new JsonObject { ["type"] = "json_object" };
        return body;
    }

    private static string RoleOf(ChatRole role) => role == ChatRole.System ? "system" : role == ChatRole.Assistant ? "assistant" : "user";

    /// <summary>OpenAI limits a schema's name to letters, digits, underscores and dashes (64).</summary>
    private static string Safe(string name)
    {
        var clean = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());
        return clean.Length is 0 ? "answer" : clean[..Math.Min(64, clean.Length)];
    }

    /// <summary>The first choice; the last streamed event (the usage) has none.</summary>
    private static JsonNode? First(JsonNode? choices) => choices is JsonArray { Count: > 0 } list ? list[0] : null;

    private static UsageDetails? UsageOf(JsonNode? usage) => usage is JsonObject u
        ? new UsageDetails
        {
            InputTokenCount = u["prompt_tokens"]?.GetValue<long>(),
            OutputTokenCount = u["completion_tokens"]?.GetValue<long>(),
            TotalTokenCount = u["total_tokens"]?.GetValue<long>()
        }
        : null;
}

/// <summary>
/// Removes personal identifiers and secrets from every message before it leaves for an external provider
/// (<see cref="Redaction"/>). The factory wraps every external client in it, so no capability can bypass it.
/// </summary>
public sealed class RedactingChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(Redacted(messages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(Redacted(messages), options, cancellationToken);

    public static List<ChatMessage> Redacted(IEnumerable<ChatMessage> messages) =>
        [.. messages.Select(m => new ChatMessage(m.Role, [.. m.Contents.Select(c => c is TextContent t ? new TextContent(Redaction.Redact(t.Text)) : c)]))];
}
