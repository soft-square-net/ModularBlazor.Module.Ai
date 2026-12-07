using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

/// <summary>
/// Where one call goes: the provider kind and address, the model, whether it leaves for an external provider, and the
/// encrypted key it needs (decrypted only by the client factory, at call time). <see cref="ProviderId"/> is null for the
/// operator's local Ollama. <see cref="Note"/> says why the route differs from the policy (lock, budget, not available).
/// </summary>
public sealed record RouteDecision(string Kind, int? ProviderId, string Endpoint, string Model, bool External,
    string? ProtectedSecret, string? Note, string? Region = null, decimal? InputPricePerMillion = null, decimal? OutputPricePerMillion = null,
    string? Currency = null, RoutingMode PolicyMode = RoutingMode.Local, string? ApiVersion = null)
{
    /// <summary>The estimated cost of a call on this route; null when it is local or the provider has no prices.</summary>
    public decimal? CostOf(long inputTokens, long outputTokens) =>
        !External || (InputPricePerMillion is null && OutputPricePerMillion is null)
            ? null
            : (inputTokens * (InputPricePerMillion ?? 0m) + outputTokens * (OutputPricePerMillion ?? 0m)) / 1_000_000m;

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
/// why. Never the other way round: a local route never becomes external here. Going external from a local route is
/// <see cref="EscalationAsync"/>, which is asked for explicitly (Deep review, or a failed check under
/// <c>local-then-external</c>) and refuses instead of falling back.</item>
/// <item>The residency rule: when the tenant lists allowed regions, a provider outside them (or with no region) is not used.</item>
/// <item>The local route is the policy's local provider when it names one (enabled, local), else the operator's Ollama.</item>
/// </list>
/// </summary>
public sealed class AiRouter(IReadRepository<AiSettings> settings, IReadRepository<AiProvider> providers,
    IReadRepository<AiUsageRecord> usage, IChatClientFactory clients, IOptions<AiOptions> options, TimeProvider clock,
    IAdapterModelSelector? adapters = null)
{
    /// <summary>
    /// The route of a capability. With a <paramref name="userId"/>, a local Ollama route may be switched to the tenant's own
    /// fine-tuned adapter (A6): only while one is active, the tenant's consent allows it, and the user falls inside its rollout.
    /// An external route is never changed.
    /// </summary>
    public async Task<Result<RouteDecision>> RouteAsync(string capability, CancellationToken ct, string? userId = null)
    {
        var route = await RouteCoreAsync(capability, ct);
        if (!route.IsSuccess || adapters is null || userId is not { Length: > 0 } || route.Value.External || route.Value.Kind != ProviderKinds.Ollama) return route;
        return await adapters.ModelForAsync(capability, userId, ct) is { } model && model != route.Value.Model
            ? route.Value with { Model = model }
            : route;
    }

    private async Task<Result<RouteDecision>> RouteCoreAsync(string capability, CancellationToken ct)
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
        if (!tenant.AllowsRegion(provider.Region))
            return (null, provider.Region is null ? "the tenant limits data to some regions and the provider's region is unknown"
                : $"provider region '{provider.Region}' is not one of the tenant's allowed regions");
        if (tenant.MonthlyExternalTokenBudget is not { } budget) return (null, "no external budget");

        var now = clock.GetUtcNow();
        var month = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var used = (await usage.ListAsync(new UsageInMonthSpec(month, externalOnly: true), ct)).Sum(u => u.TotalTokens);
        if (used >= budget) return (null, "external budget used up");

        return (new RouteDecision(provider.Kind, provider.Id, provider.Endpoint, provider.ModelFor(structured), External: true,
            provider.ProtectedSecret, null, provider.Region, provider.InputPricePerMillion, provider.OutputPricePerMillion, provider.Currency, policy.Mode,
            provider.ApiVersion), "");
    }

    /// <summary>
    /// The external route for one explicit escalation: a Deep review, or the single external try after a local answer failed
    /// validation under <c>local-then-external</c>. It never falls back to local (the caller decides what to do when it is
    /// refused) and is refused when:
    /// <list type="bullet">
    /// <item>the capability's policy is not <c>local-then-external</c> or <c>external</c> (local and off never go out);</item>
    /// <item>the tenant's local-only lock is on (the lock always wins);</item>
    /// <item>the policy names no enabled provider with a key, of a kind this deployment can call, in an allowed region;</item>
    /// <item>this month's external budget is used up (or none is set).</item>
    /// </list>
    /// Permission (<c>ai.escalate</c>) is the caller's to check, with the user in hand.
    /// </summary>
    public async Task<Result<RouteDecision>> EscalationAsync(string capability, CancellationToken ct)
    {
        if (!Capabilities.IsKnown(capability)) return Result<RouteDecision>.Invalid(new ValidationError(nameof(capability), $"Unknown capability '{capability}'."));
        var tenant = await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) ?? AiSettings.Default();
        var policy = tenant.PolicyFor(capability);
        if (policy.Mode is not (RoutingMode.LocalThenExternal or RoutingMode.External))
            return Result<RouteDecision>.Forbidden($"The tenant's policy for '{capability}' does not allow an external provider.");
        if (tenant.LocalOnly) return Result<RouteDecision>.Forbidden("The tenant's local-only lock is on: nothing is sent to an external provider.");

        var (route, refusal) = await ExternalAsync(tenant, policy, Capabilities.IsStructured(capability), ct);
        return route is not null ? route : Result<RouteDecision>.Forbidden($"An external review is not possible: {refusal}.");
    }

    private async Task<Result<RouteDecision>> LocalAsync(CapabilityPolicy policy, bool structured, string? note, CancellationToken ct)
    {
        if (policy.LocalProviderId is { } id)
        {
            var provider = await providers.FirstOrDefaultAsync(new ProviderByIdSpec(id), ct);
            if (provider is { Enabled: true, IsLocal: true } && clients.Supports(provider.Kind))
                return new RouteDecision(provider.Kind, provider.Id, provider.Endpoint, provider.ModelFor(structured), false, null, note, PolicyMode: policy.Mode);
            note = note is null ? "local provider unavailable" : $"{note}; local provider unavailable";
        }

        var ollama = options.Value.Ollama;
        if (string.IsNullOrWhiteSpace(ollama.Endpoint) || !clients.Supports(ProviderKinds.Ollama))
            return Result<RouteDecision>.Unavailable("No local model is configured: set Ai:Ollama:Endpoint, or add a local provider for the tenant.");
        return new RouteDecision(ProviderKinds.Ollama, null, ollama.Endpoint.TrimEnd('/'), ollama.ModelFor(structured), false, null, note, PolicyMode: policy.Mode);
    }
}
