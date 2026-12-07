using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Settings;

/// <summary>One capability's policy (every capability is listed; those without one show the default, local).</summary>
public sealed record PolicyDto(string Capability, RoutingMode Mode, int? LocalProviderId, int? ExternalProviderId);

/// <summary>
/// The tenant's AI settings. <see cref="ExternalTokensThisMonth"/>: tokens external providers used this calendar month
/// (UTC). <see cref="DefaultLocalModel"/>: the operator's Ollama model, the local default (null: none configured).
/// <see cref="Version"/> is 0 until someone saves settings.
/// </summary>
/// <param name="LearnFromFeedback">Editors' decisions are recorded and a tenant's accepted pairs become few-shot examples.</param>
/// <param name="TrainingConsent">What recorded feedback may be used for beyond few-shot examples (none, own adapter, contribute).</param>
/// <param name="AllowedRegions">Regions external providers may process the tenant's data in; empty: no rule.</param>
/// <param name="TrackBehavior">The studio's behavior events are recorded for users who have not opted out (A5; off by default).</param>
public sealed record SettingsDto(bool LocalOnly, long? MonthlyExternalTokenBudget, long ExternalTokensThisMonth, IReadOnlyList<PolicyDto> Policies,
    string? DefaultLocalModel, int Version, bool LearnFromFeedback = true, TrainingConsent TrainingConsent = TrainingConsent.None,
    IReadOnlyList<string>? AllowedRegions = null, bool TrackBehavior = false);

public sealed record GetSettingsQuery : IQuery<Result<SettingsDto>>;

public sealed class GetSettingsHandler(IReadRepository<AiSettings> settings, IReadRepository<AiUsageRecord> usage,
    Microsoft.Extensions.Options.IOptions<AiOptions> options, TimeProvider clock) : IQueryHandler<GetSettingsQuery, Result<SettingsDto>>
{
    public async ValueTask<Result<SettingsDto>> Handle(GetSettingsQuery query, CancellationToken ct)
    {
        var tenant = await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) ?? AiSettings.Default();
        return await SettingsView.FromAsync(tenant, usage, options.Value, clock, ct);
    }
}

/// <summary>Save the tenant's settings. <paramref name="Version"/> is the version the caller read (0 for the first save).</summary>
public sealed record UpdateSettingsCommand(int Version, bool LocalOnly, long? MonthlyExternalTokenBudget, IReadOnlyList<PolicyDto> Policies,
    bool LearnFromFeedback = true, TrainingConsent TrainingConsent = TrainingConsent.None, IReadOnlyList<string>? AllowedRegions = null,
    bool TrackBehavior = false) : ICommand<Result<SettingsDto>>;

public sealed class UpdateSettingsHandler(IRepository<AiSettings> settings, IReadRepository<AiProvider> providers, IReadRepository<AiUsageRecord> usage,
    IAccessScopes access, Microsoft.Extensions.Options.IOptions<AiOptions> options, TimeProvider clock, IRepository<AiBehaviorEvent> behavior,
    IRepository<TrainingDataset>? trainingDatasets = null)
    : ICommandHandler<UpdateSettingsCommand, Result<SettingsDto>>
{
    public async ValueTask<Result<SettingsDto>> Handle(UpdateSettingsCommand command, CancellationToken ct)
    {
        var tenant = await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct);
        var current = tenant?.Version ?? 0;
        if (current != command.Version)
            return Result<SettingsDto>.Conflict($"The settings are at version {current}, not {command.Version}; reload them and try again.");

        var known = (await providers.ListAsync(new ProvidersSpec(), ct)).ToDictionary(p => p.Id);
        var errors = new List<ValidationError>();
        foreach (var p in command.Policies)
        {
            if (p.LocalProviderId is { } local && !(known.TryGetValue(local, out var l) && l.IsLocal))
                errors.Add(new ValidationError(p.Capability, $"Provider {local} is not one of the tenant's local providers."));
            if (p.ExternalProviderId is { } external && !(known.TryGetValue(external, out var e) && !e.IsLocal))
                errors.Add(new ValidationError(p.Capability, $"Provider {external} is not one of the tenant's external providers."));
        }

        if (errors.Count > 0) return Result<SettingsDto>.Invalid(errors);

        // Policies equal to the default are not stored: a capability without a row is local on the default provider.
        var changes = command.Policies
            .Where(p => p.Mode != RoutingMode.Local || p.LocalProviderId is not null || p.ExternalProviderId is not null)
            .Select(p => new PolicyChange(p.Capability, p.Mode, p.LocalProviderId, p.ExternalProviderId))
            .ToList();
        var isNew = tenant is null;
        tenant ??= AiSettings.Default();
        var previousConsent = tenant.TrainingConsent;
        try
        {
            tenant.Update(access.UserId ?? "", command.LocalOnly, command.MonthlyExternalTokenBudget, changes, clock.GetUtcNow(),
                command.LearnFromFeedback, command.TrainingConsent, command.AllowedRegions, command.TrackBehavior);
        }
        catch (DomainException e)
        {
            return Result<SettingsDto>.Invalid(new ValidationError("settings", e.Message));
        }

        // Turning tracking off removes what it recorded: nothing is kept for a tenant that does not track.
        if (!command.TrackBehavior) await behavior.DeleteRangeAsync(new ExpiredBehaviorSpec(null), ct);

        // Consent is revocable (A6): datasets made for a higher level than the tenant now allows are deleted. (An adapter stops
        // serving at once: the router checks the consent as it is now. It stays registered, switched off.)
        if (trainingDatasets is not null && command.TrainingConsent < previousConsent)
        {
            var revoked = (await trainingDatasets.ListAsync(new DatasetsSpec(), ct)).Where(d => d.ConsentLevel > command.TrainingConsent).ToList();
            if (revoked.Count > 0) await trainingDatasets.DeleteRangeAsync(revoked, ct);
        }

        if (isNew) await settings.AddAsync(tenant, ct);
        else await settings.UpdateAsync(tenant, ct);
        return await SettingsView.FromAsync(tenant, usage, options.Value, clock, ct);
    }
}

internal static class SettingsView
{
    public static async Task<Result<SettingsDto>> FromAsync(AiSettings tenant, IReadRepository<AiUsageRecord> usage, AiOptions options,
        TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var month = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var external = (await usage.ListAsync(new UsageInMonthSpec(month, externalOnly: true), ct)).Sum(u => u.TotalTokens);
        var policies = Capabilities.All
            .Select(c => tenant.PolicyFor(c))
            .Select(p => new PolicyDto(p.Capability, p.Mode, p.LocalProviderId, p.ExternalProviderId))
            .ToList();
        var model = string.IsNullOrWhiteSpace(options.Ollama.Endpoint) ? null : options.Ollama.ChatModel;
        return new SettingsDto(tenant.LocalOnly, tenant.MonthlyExternalTokenBudget, external, policies, model, tenant.Version,
            tenant.LearnFromFeedback, tenant.TrainingConsent, tenant.RegionList, tenant.TrackBehavior);
    }
}
