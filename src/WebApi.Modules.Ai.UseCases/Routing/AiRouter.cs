using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

/// <summary>
/// Where one call goes: the provider kind and address, the model, whether it leaves for an external provider, and the
/// encrypted key it needs (decrypted only by the client factory, at call time). <see cref="ProviderId"/> is null for the
/// operator's local Ollama. <see cref="Note"/> says why the route differs from the policy (lock, budget, not available).
/// </summary>
public sealed record RouteDecision(string Kind, int? ProviderId, string Endpoint, string Model, bool External,
    string? ProtectedSecret, string? Note)
{
    /// <summary>What the result says served it, e.g. <c>ollama:qwen3:8b</c>.</summary>
    public string ServedBy => $"{Kind}:{Model}";
}

/// <summary>
/// Picks the route of a capability for the current tenant, from its settings (<see cref="AiSettings"/>), its providers
/// and the operator's Ollama (<c>Ai:Ollama</c>). The rules, in order:
/// <list type="number">
/// <item>A capability whose policy is <see cref="RoutingMode.Off"/> is refused.</item>
/// <item>The local-only lock wins: nothing goes external while it is on (the call is served locally).</item>
/// <item>An external route needs an enabled external provider with a key, a kind this deployment supports, and budget
/// left this month; when one of these is missing the call is served locally and <see cref="RouteDecision.Note"/> says
/// why. Never the other way round: a local route never becomes external here (escalation is explicit, A4).</item>
/// <item>The local route is the policy's local provider when it names one (enabled, local), else the operator's Ollama.</item>
/// </list>
/// </summary>
public sealed class AiRouter(IReadRepository<AiSettings> settings, IReadRepository<AiProvider> providers,
    IReadRepository<AiUsageRecord> usage, IChatClientFactory clients, IOptions<AiOptions> options, TimeProvider clock)
{
    public async Task<Result<RouteDecision>> RouteAsync(string capability, CancellationToken ct)
    {
        if (!Capabilities.IsKnown(capability)) return Result<RouteDecision>.Invalid(new ValidationError(nameof(capability), $"Unknown capability '{capability}'."));
        var tenant = await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) ?? AiSettings.Default();
        var policy = tenant.PolicyFor(capability);
        var structured = Capabilities.IsStructured(capability);

        if (policy.Mode == RoutingMode.Off)
            return Result<RouteDecision>.Forbidden($"The assistant's '{capability}' is turned off for this tenant.");

        string? note = null;
        if (policy.Mode == RoutingMode.External)
        {
            if (tenant.LocalOnly) note = "local-only lock";
            else
            {
                var (external, refusal) = await ExternalAsync(tenant, policy, structured, ct);
                if (external is not null) return external;
                note = refusal;
            }
        }

        return await LocalAsync(policy, structured, note, ct);
    }

    private async Task<(RouteDecision? Route, string Refusal)> ExternalAsync(AiSettings tenant, CapabilityPolicy policy, bool structured, CancellationToken ct)
    {
        if (policy.ExternalProviderId is not { } id) return (null, "no external provider");
        var provider = await providers.FirstOrDefaultAsync(new ProviderByIdSpec(id), ct);
        if (provider is null || !provider.Enabled || provider.IsLocal) return (null, "external provider unavailable");
        if (!provider.HasSecret) return (null, "external provider has no API key");
        if (!clients.Supports(provider.Kind)) return (null, $"provider kind '{provider.Kind}' is not available in this version");
        if (tenant.MonthlyExternalTokenBudget is not { } budget) return (null, "no external budget");

        var now = clock.GetUtcNow();
        var month = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var used = (await usage.ListAsync(new UsageInMonthSpec(month, externalOnly: true), ct)).Sum(u => u.TotalTokens);
        if (used >= budget) return (null, "external budget used up");

        return (new RouteDecision(provider.Kind, provider.Id, provider.Endpoint, provider.ModelFor(structured), External: true,
            provider.ProtectedSecret, null), "");
    }

    private async Task<Result<RouteDecision>> LocalAsync(CapabilityPolicy policy, bool structured, string? note, CancellationToken ct)
    {
        if (policy.LocalProviderId is { } id)
        {
            var provider = await providers.FirstOrDefaultAsync(new ProviderByIdSpec(id), ct);
            if (provider is { Enabled: true, IsLocal: true } && clients.Supports(provider.Kind))
                return new RouteDecision(provider.Kind, provider.Id, provider.Endpoint, provider.ModelFor(structured), false, null, note);
            note = note is null ? "local provider unavailable" : $"{note}; local provider unavailable";
        }

        var ollama = options.Value.Ollama;
        if (string.IsNullOrWhiteSpace(ollama.Endpoint) || !clients.Supports(ProviderKinds.Ollama))
            return Result<RouteDecision>.Unavailable("No local model is configured: set Ai:Ollama:Endpoint, or add a local provider for the tenant.");
        return new RouteDecision(ProviderKinds.Ollama, null, ollama.Endpoint.TrimEnd('/'), ollama.ModelFor(structured), false, null, note);
    }
}
