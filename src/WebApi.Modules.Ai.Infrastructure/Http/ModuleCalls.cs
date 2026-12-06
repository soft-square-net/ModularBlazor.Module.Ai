using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;

/// <summary>
/// Calls to other modules through the gateway (<c>Ai:ApiBaseUrl</c>), as the user who started the job: their access
/// token and tenant, captured from the request (jobs run outside it). Their permissions apply, so the assistant never
/// reads what the user may not.
/// </summary>
public abstract class ModuleCall(HttpClient http, IOptions<AiOptions> options)
{
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CallerCredentials caller, CancellationToken ct)
    {
        var baseUrl = Gateway(options.Value.ApiBaseUrl)
                      ?? throw new ModuleUnavailableException("Ai:ApiBaseUrl is not set to an http(s) address.");
        using var request = new HttpRequestMessage(method, baseUrl + path);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        if (caller.Authorization is { Length: > 0 } authorization) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        request.Headers.TryAddWithoutValidation(TenancyNames.Header, caller.TenantId);
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new ModuleUnavailableException($"{Module} could not be reached.", e);
        }
    }

    protected abstract string Module { get; }

    protected T Read<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or KeyNotFoundException)
        {
            throw new ModuleUnavailableException($"{Module} sent an answer the assistant does not understand.", e);
        }
    }

    protected void EnsureAnswered(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new ModuleUnavailableException($"{Module} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
    }

    /// <summary>The gateway's address without a trailing slash; null when the setting is not an absolute http(s) address.</summary>
    public static string? Gateway(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? baseUrl.TrimEnd('/')
            : null;
}

/// <summary>
/// <see cref="IPostReader"/> over Content's <c>GET /api/content/posts/{id}</c>: the working document's root values and
/// style, the root field, the version, and the text of the title, body and contents (for the prompt). 403 and 404 mean
/// "not for this user" (null); anything else unexpected is unavailable.
/// </summary>
public sealed class ContentPostReader(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IPostReader
{
    protected override string Module => "Content";

    public async Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/content/posts/{postId}", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        EnsureAnswered(response);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return Read(() => Parse(body));
    }

    public static PostForAi Parse(JsonElement post)
    {
        var document = post.GetProperty("document");
        var texts = new List<string>();
        if (post.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String) texts.Add(b.GetString()!);
        Collect(document.GetProperty("content"), texts);
        if (document.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray()) CollectNode(child, texts);

        return new PostForAi(
            post.GetProperty("id").GetInt32(),
            post.GetProperty("version").GetInt32(),
            post.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "",
            document.GetProperty("schemaId").GetString()!,
            document.GetProperty("schemaVersion").GetInt32(),
            document.GetProperty("content").Clone(),
            document.TryGetProperty("style", out var style) ? style.Clone() : JsonSerializer.SerializeToElement(new { }),
            texts.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList())
        {
            Translations = Translations(post)
        };
    }

    /// <summary>
    /// The text of each translation (<c>translations[].nodes.{node}.{key}.value</c>: a string or a list of strings), by
    /// language. A translation without text is left out.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Translations(JsonElement post)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (!post.TryGetProperty("translations", out var translations) || translations.ValueKind != JsonValueKind.Array) return result;
        foreach (var translation in translations.EnumerateArray())
        {
            if (translation.ValueKind != JsonValueKind.Object
                || !translation.TryGetProperty("language", out var l) || l.ValueKind != JsonValueKind.String
                || l.GetString() is not { Length: > 0 } language
                || !translation.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Object) continue;
            var texts = new List<string>();
            foreach (var node in nodes.EnumerateObject())
            {
                if (node.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var value in node.Value.EnumerateObject())
                    if (value.Value.ValueKind == JsonValueKind.Object && value.Value.TryGetProperty("value", out var text))
                        Collect(text, texts);
            }
            var kept = texts.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (kept.Count > 0) result[language] = kept;
        }
        return result;
    }

    private static void CollectNode(JsonElement node, List<string> texts)
    {
        if (node.TryGetProperty("content", out var content)) Collect(content, texts);
        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray()) CollectNode(child, texts);
    }

    /// <summary>Every string in the values (headlines, paragraphs, captions), in document order.</summary>
    private static void Collect(JsonElement value, List<string> texts)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                texts.Add(value.GetString()!);
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) Collect(item, texts);
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject()) Collect(property.Value, texts);
                break;
        }
    }
}

/// <summary>
/// <see cref="IFieldCatalog"/> over DynamicFields: <c>GET /api/dynamicfields/fields/{key}/versions/{n}</c> (its
/// <c>contentSchema</c>) and <c>POST /api/dynamicfields/content/validate-node</c>. A report counts as valid only when it
/// says so; a body without a verdict is unavailable, never a pass.
/// </summary>
public sealed class DynamicFieldsCatalog(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IFieldCatalog
{
    protected override string Module => "DynamicFields";

    private sealed record ReportWire(bool? Valid, List<IssueWire>? Issues);

    private sealed record IssueWire(string? Path, string? Message);

    public async Task<JsonElement?> ContentSchemaAsync(string fieldKey, int version, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get,
            $"/api/dynamicfields/fields/{Uri.EscapeDataString(fieldKey)}/versions/{version}", null, caller, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureAnswered(response);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return Read(() => body.GetProperty("contentSchema").Clone());
    }

    public async Task<IReadOnlyList<FieldIssue>> ValidateAsync(string fieldKey, int version, JsonElement content, JsonElement style,
        CallerCredentials caller, CancellationToken ct)
    {
        var body = new { field = fieldKey, fieldVersion = version, content, style };
        using var response = await SendAsync(HttpMethod.Post, "/api/dynamicfields/content/validate-node", body, caller, ct);
        EnsureAnswered(response);
        var report = await response.Content.ReadFromJsonAsync<ReportWire>(Json, ct);
        if (report?.Valid is not { } valid) throw new ModuleUnavailableException("DynamicFields sent no validation report.");
        var issues = (report.Issues ?? []).Select(i => new FieldIssue(i.Path ?? "/content", i.Message ?? "Invalid.")).ToList();
        if (!valid && issues.Count == 0) issues.Add(new FieldIssue("/content", "DynamicFields found the values invalid."));
        return issues;
    }
}

/// <summary>
/// <see cref="IKeywordMatcher"/> over Keywords' <c>POST /api/keywords/concepts/match</c>. Keywords is optional, so any
/// failure (not installed: 404; no <c>keywords.read</c>: 403; unreachable; an answer it does not understand) is null,
/// and the SEO job keeps the names as hints instead of failing.
/// </summary>
public sealed class KeywordsMatcher(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IKeywordMatcher, IConceptLookup
{
    protected override string Module => "Keywords";

    private sealed record TermWire(string? Term, bool? Exact, List<ConceptWire>? Matches);

    private sealed record ConceptWire(int Id, string? Name, string? Type, string? Slug, double? Score);

    public async Task<IReadOnlyList<TermMatch>?> MatchAsync(ConceptMatchRequest request, CallerCredentials caller, CancellationToken ct)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/keywords/concepts/match", request, caller, ct);
            if (!response.IsSuccessStatusCode) return null;
            var terms = await response.Content.ReadFromJsonAsync<List<TermWire>>(Json, ct);
            return terms is null ? null : Map(terms);
        }
        catch (Exception e) when (e is ModuleUnavailableException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private sealed record SummaryWire(int Id, string? Name, string? Type, string? Slug);

    /// <summary><c>GET /api/keywords/concepts/lookup?ids=…&amp;language=…</c>: the concepts' names in the language (A3's votes). Null when Keywords does not answer.</summary>
    public async Task<IReadOnlyList<ConceptMatch>?> LookupAsync(IReadOnlyList<int> ids, string language, CallerCredentials caller, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        try
        {
            var query = string.Join('&', ids.Take(50).Select(i => $"ids={i.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))
                        + (string.IsNullOrWhiteSpace(language) ? "" : $"&language={Uri.EscapeDataString(language)}");
            using var response = await SendAsync(HttpMethod.Get, "/api/keywords/concepts/lookup?" + query, null, caller, ct);
            if (!response.IsSuccessStatusCode) return null;
            var concepts = await response.Content.ReadFromJsonAsync<List<SummaryWire>>(Json, ct);
            return concepts?.Where(c => c.Id > 0 && c.Name is { Length: > 0 }).Select(c => new ConceptMatch(c.Id, c.Name!, c.Type, c.Slug, 1)).ToList();
        }
        catch (Exception e) when (e is ModuleUnavailableException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static List<TermMatch> Map(List<TermWire> terms) =>
    [
        .. terms.Where(t => t.Term is { Length: > 0 }).Select(t => new TermMatch(t.Term!, t.Exact == true,
            [.. (t.Matches ?? []).Where(m => m.Id > 0).Select(m => new ConceptMatch(m.Id, m.Name ?? "", m.Type, m.Slug, m.Score ?? 0))]))
    ];
}
