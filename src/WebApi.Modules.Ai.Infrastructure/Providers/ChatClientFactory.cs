using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers;

/// <summary>
/// The <see cref="IChatClient"/> of a route: OllamaSharp's client for Ollama (its own API: structured output with a JSON
/// schema, streaming, token usage), and <see cref="OpenAiChatClient"/> for <c>openai</c>, <c>openai-compatible</c> (A4) and
/// <c>azure-openai</c> (a deployment, its API version and the <c>api-key</c> header). An external client reads
/// the tenant's key here, at call time (<see cref="ISecretProtector"/>; a key that cannot be read stops the call) and is
/// always wrapped in <see cref="RedactingChatClient"/>.
/// <para>Every client gets its own <see cref="HttpClient"/> over the module's handler (<see cref="ModuleHttp"/>: no
/// static clients and no factory timers, so nothing outlives the module), with the module's call timeout.</para>
/// </summary>
public sealed class ChatClientFactory(ModuleHttp http, IOptions<AiOptions> options, ISecretProtector protector) : IChatClientFactory
{
    public bool Supports(string kind) => kind is ProviderKinds.Ollama or ProviderKinds.OpenAi or ProviderKinds.OpenAiCompatible or ProviderKinds.AzureOpenAi;

    public IChatClient Create(RouteDecision route, string tenantId)
    {
        if (!Supports(route.Kind)) throw new NotSupportedException($"Provider kind '{route.Kind}' is not available in this version.");
        var timeout = TimeSpan.FromSeconds(Math.Max(10, options.Value.CallTimeoutSeconds));

        if (route.Kind == ProviderKinds.Ollama)
        {
            if (!Uri.TryCreate(route.Endpoint.TrimEnd('/') + "/", UriKind.Absolute, out var endpoint))
                throw new InvalidOperationException("The provider's endpoint is not an absolute address.");
            var client = http.Create(timeout);
            client.BaseAddress = endpoint;
            return new NoThinkChatClient(new OllamaApiClient(client, route.Model));
        }

        if (route.ProtectedSecret is null || protector.Unprotect(tenantId, route.ProtectedSecret) is not { Length: > 0 } key)
            throw new InvalidOperationException("The provider's API key is missing or cannot be read; set it again.");
        if (route.Kind == ProviderKinds.AzureOpenAi)
        {
            if (string.IsNullOrWhiteSpace(route.Endpoint) || !Uri.TryCreate(route.Endpoint.Trim(), UriKind.Absolute, out _))
                throw new InvalidOperationException("The provider's endpoint is not an absolute address.");
            var version = string.IsNullOrWhiteSpace(route.ApiVersion) ? AiProvider.DefaultAzureApiVersion : route.ApiVersion;
            return new RedactingChatClient(new OpenAiChatClient(http.Create(timeout), route.Endpoint, route.Model, key, newTokenLimit: false, azureApiVersion: version));
        }

        var address = OpenAiChatClient.Normalize(route.Endpoint);
        if (!Uri.TryCreate(address, UriKind.Absolute, out _)) throw new InvalidOperationException("The provider's endpoint is not an absolute address.");
        return new RedactingChatClient(new OpenAiChatClient(http.Create(timeout), address, route.Model, key, newTokenLimit: route.Kind == ProviderKinds.OpenAi));
    }
}
