namespace soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;

/// <summary>
/// What a tenant allows its editors' feedback to be used for (decided by <c>ai.configure</c>, audited by
/// <see cref="AiSettings.UpdatedBy"/>). Every feedback record keeps the value in force when it was captured.
/// </summary>
public enum TrainingConsent
{
    /// <summary>The default: feedback only feeds few-shot examples inside this tenant; it is never used to train.</summary>
    None = 0,

    /// <summary>Accepted pairs may train this tenant's own adapter, which serves only this tenant (A6).</summary>
    OwnAdapter = 1,

    /// <summary>Pairs may also go into a shared base adapter. Explicit, off by default, revocable (A6).</summary>
    Contribute = 2
}

/// <summary>One capability's policy as an editor sends it (see <see cref="AiSettings.Update"/>).</summary>
public sealed record PolicyChange(string Capability, RoutingMode Mode, int? LocalProviderId, int? ExternalProviderId);

/// <summary>
/// A tenant's AI settings: at most one row per tenant (none: <see cref="Default"/>). <see cref="LocalOnly"/> is the
/// tenant-wide lock: while it is on, nothing is sent to an external provider, whatever a capability's policy says.
/// <see cref="Policies"/> say how each capability is served; a capability without one is served locally.
/// </summary>
public sealed class AiSettings : AggregateRoot<int>, ITenantOwned
{
    /// <summary>The largest monthly token budget a tenant can set for external providers.</summary>
    public const long MaxMonthlyTokens = 10_000_000_000;

    public const int UserIdLength = 128;

    private readonly List<CapabilityPolicy> _policies = [];

    private AiSettings() { } // EF Core

    public string TenantId { get; set; } = "";

    /// <summary>On: nothing leaves for an external provider. On by default, so a tenant stays local until it decides otherwise.</summary>
    public bool LocalOnly { get; private set; } = true;

    /// <summary>Tokens (in and out) external providers may use per calendar month (UTC). Null: none (external calls are refused).</summary>
    public long? MonthlyExternalTokenBudget { get; private set; }

    /// <summary>
    /// On (the default): editors' decisions on suggestions are recorded (as a disposition and the values, never the user's
    /// text outside the suggestion) and a tenant's accepted pairs become few-shot examples. Off: nothing is recorded and no
    /// examples are used.
    /// </summary>
    public bool LearnFromFeedback { get; private set; } = true;

    /// <summary>What recorded feedback may be used for beyond few-shot examples.</summary>
    public TrainingConsent TrainingConsent { get; private set; }

    /// <summary>
    /// On (the default for a tenant that has not saved settings): the studio's behavior events (view switched, selection changed,
    /// shortcut used) of the users who have not opted out are recorded, to adapt each user's own shortcut chips and for their
    /// managers' team view (A5). Off: nothing is recorded. Turning it off deletes what was recorded. A tenant that saved its
    /// settings keeps the value it saved.
    /// </summary>
    public bool TrackBehavior { get; private set; } = true;

    /// <summary>
    /// The regions (lower case, comma separated, e.g. <c>eu,me</c>) external providers may process the tenant's data in:
    /// a provider whose region is not listed (or unknown) is never used. Empty: no residency rule.
    /// </summary>
    public string AllowedRegions { get => _allowedRegions ?? ""; private set => _allowedRegions = value; }

    /// <summary>Null when read back from Oracle, which stores '' as NULL (the column takes NULL there).</summary>
    private string? _allowedRegions = "";

    public IReadOnlyList<CapabilityPolicy> Policies => _policies;

    public DateTimeOffset UpdatedAt { get; private set; }
    public string UpdatedBy { get; private set; } = "";

    /// <summary>Bumped by every change; a concurrency token.</summary>
    public int Version { get; private set; }

    /// <summary>The settings of a tenant nobody configured: local only, no budget, every capability local. Not saved.</summary>
    public static AiSettings Default() => new();

    /// <summary>The policy of a capability; one without a policy is <see cref="RoutingMode.Local"/> on the default local provider.</summary>
    public CapabilityPolicy PolicyFor(string capability) =>
        _policies.FirstOrDefault(p => p.Capability == capability) ?? CapabilityPolicy.Default(capability);

    public const int AllowedRegionsMaxLength = 200;

    /// <summary>The allowed regions as a list (empty: no rule).</summary>
    public IReadOnlyList<string> RegionList => AllowedRegions.Length == 0 ? [] : AllowedRegions.Split(',');

    /// <summary>Whether an external provider in <paramref name="region"/> may process the tenant's data (an unknown region never may, once a rule exists).</summary>
    public bool AllowsRegion(string? region) =>
        AllowedRegions.Length == 0 || (!string.IsNullOrWhiteSpace(region) && RegionList.Contains(region.Trim().ToLowerInvariant(), StringComparer.Ordinal));

    /// <summary>Normalises a list of regions: trimmed, lower case, no duplicates, no empty names.</summary>
    public static string NormalizeRegions(IEnumerable<string>? regions) =>
        string.Join(',', (regions ?? []).Select(r => r.Trim().ToLowerInvariant()).Where(r => r.Length > 0).Distinct(StringComparer.Ordinal));

    public void Update(string by, bool localOnly, long? monthlyExternalTokenBudget, IReadOnlyList<PolicyChange> policies, DateTimeOffset now,
        bool learnFromFeedback = true, TrainingConsent trainingConsent = TrainingConsent.None, IEnumerable<string>? allowedRegions = null, bool trackBehavior = true)
    {
        if (string.IsNullOrWhiteSpace(by)) throw new DomainException("Settings need the user who changes them.");
        if (monthlyExternalTokenBudget is < 0 or > MaxMonthlyTokens)
            throw new DomainException($"The monthly token budget is 0 to {MaxMonthlyTokens}.");
        var duplicates = policies.GroupBy(p => p.Capability).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0) throw new DomainException($"A capability has one policy: {string.Join(", ", duplicates)}.");
        foreach (var p in policies)
        {
            if (!Capabilities.IsKnown(p.Capability)) throw new DomainException($"Unknown capability '{p.Capability}'.");
            if (!Enum.IsDefined(p.Mode)) throw new DomainException($"Unknown routing mode for '{p.Capability}'.");
            if (p.Mode is RoutingMode.External or RoutingMode.LocalThenExternal && p.ExternalProviderId is null)
                throw new DomainException($"'{p.Capability}' needs the external provider it may use.");
        }

        if (!Enum.IsDefined(trainingConsent)) throw new DomainException("Unknown training consent.");
        var regions = NormalizeRegions(allowedRegions);
        if (regions.Length > AllowedRegionsMaxLength) throw new DomainException($"The allowed regions are at most {AllowedRegionsMaxLength} characters.");
        if (!learnFromFeedback && trainingConsent != TrainingConsent.None)
            throw new DomainException("Training consent needs feedback to be recorded; turn learning on, or set the consent to none.");

        TrackBehavior = trackBehavior;
        LearnFromFeedback = learnFromFeedback;
        TrainingConsent = trainingConsent;
        AllowedRegions = regions;
        LocalOnly = localOnly;
        MonthlyExternalTokenBudget = monthlyExternalTokenBudget;
        _policies.RemoveAll(existing => policies.All(p => p.Capability != existing.Capability));
        foreach (var p in policies)
        {
            var existing = _policies.FirstOrDefault(e => e.Capability == p.Capability);
            if (existing is null) _policies.Add(CapabilityPolicy.Create(p.Capability, p.Mode, p.LocalProviderId, p.ExternalProviderId));
            else existing.Set(p.Mode, p.LocalProviderId, p.ExternalProviderId);
        }

        UpdatedBy = by;
        UpdatedAt = now;
        Version++;
    }

    /// <summary>A provider was deleted: the policies that named it fall back to the defaults (local, operator's Ollama).</summary>
    public void ForgetProvider(int providerId, DateTimeOffset now)
    {
        var changed = false;
        foreach (var p in _policies.Where(p => p.LocalProviderId == providerId || p.ExternalProviderId == providerId))
        {
            var external = p.ExternalProviderId == providerId ? null : p.ExternalProviderId;
            var mode = external is null && p.Mode is RoutingMode.External or RoutingMode.LocalThenExternal ? RoutingMode.Local : p.Mode;
            p.Set(mode, p.LocalProviderId == providerId ? null : p.LocalProviderId, external);
            changed = true;
        }

        if (!changed) return;
        UpdatedAt = now;
        Version++;
    }
}

/// <summary>
/// How one capability is served for the tenant. <see cref="LocalProviderId"/>: the tenant's own local provider (null:
/// the operator's Ollama from the module settings). <see cref="ExternalProviderId"/>: the external provider the
/// external modes may use.
/// </summary>
public sealed class CapabilityPolicy : EntityBase<int>
{
    public const int CapabilityMaxLength = 30;

    private CapabilityPolicy() { } // EF Core

    public int AiSettingsId { get; private set; }
    public string Capability { get; private set; } = "";
    public RoutingMode Mode { get; private set; }
    public int? LocalProviderId { get; private set; }
    public int? ExternalProviderId { get; private set; }

    public static CapabilityPolicy Default(string capability) => new() { Capability = capability, Mode = RoutingMode.Local };

    internal static CapabilityPolicy Create(string capability, RoutingMode mode, int? localProviderId, int? externalProviderId) =>
        new() { Capability = capability, Mode = mode, LocalProviderId = localProviderId, ExternalProviderId = externalProviderId };

    internal void Set(RoutingMode mode, int? localProviderId, int? externalProviderId)
    {
        Mode = mode;
        LocalProviderId = localProviderId;
        ExternalProviderId = externalProviderId;
    }
}
