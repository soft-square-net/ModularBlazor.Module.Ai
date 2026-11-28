using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers;

/// <summary>
/// The <see cref="IChatClient"/> of a route. A1 talks to Ollama only (OllamaSharp's client, over Ollama's own API:
/// structured output with a JSON schema, streaming, token usage); the external kinds (OpenAI, Azure OpenAI,
/// OpenAI-compatible) come with A4, and until then <see cref="Supports"/> is false for them, so the router serves those
/// calls locally and says so.
/// <para>Every client gets a fresh <see cref="HttpClient"/> from the module's <see cref="IHttpClientFactory"/> (no
/// static clients, so nothing outlives the module), with the module's call timeout.</para>
/// </summary>
public sealed class ChatClientFactory(IHttpClientFactory http, IOptions<AiOptions> options) : IChatClientFactory
{
    public const string HttpClientName = "ai-models";

    public bool Supports(string kind) => kind == ProviderKinds.Ollama;

    public IChatClient Create(RouteDecision route, string tenantId)
    {
        if (!Supports(route.Kind)) throw new NotSupportedException($"Provider kind '{route.Kind}' is not available in this version.");
        if (!Uri.TryCreate(route.Endpoint.TrimEnd('/') + "/", UriKind.Absolute, out var endpoint))
            throw new InvalidOperationException("The provider's endpoint is not an absolute address.");

        var client = http.CreateClient(HttpClientName);
        client.BaseAddress = endpoint;
        client.Timeout = TimeSpan.FromSeconds(Math.Max(10, options.Value.CallTimeoutSeconds));
        return new OllamaApiClient(client, route.Model);
    }
}
