using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;

namespace soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;

/// <summary>
/// One model call, for metering: who, which capability, which provider and model, tokens and time. Never the prompt or
/// the answer. External calls count against the tenant's monthly budget.
/// </summary>
public sealed class AiUsageRecord : AggregateRoot<long>, ITenantOwned
{
    public const int UserIdLength = 128;
    public const int OutcomeMaxLength = 30;

    private AiUsageRecord() { } // EF Core

    public string TenantId { get; set; } = "";
    public string UserId { get; private set; } = "";
    public string Capability { get; private set; } = "";
    public string ProviderKind { get; private set; } = "";

    /// <summary>The tenant's provider; null for the operator's local Ollama.</summary>
    public int? ProviderId { get; private set; }

    public string Model { get; private set; } = "";
    public bool External { get; private set; }
    public long InputTokens { get; private set; }
    public long OutputTokens { get; private set; }
    public int DurationMs { get; private set; }

    /// <summary>See <see cref="UsageOutcomes"/>.</summary>
    public string Outcome { get; private set; } = "";

    public DateTimeOffset At { get; private set; }

    /// <summary>The estimated cost of an external call, from the provider's prices when the call was made; null: local, or no prices.</summary>
    public decimal? Cost { get; private set; }

    /// <summary>The currency of <see cref="Cost"/>.</summary>
    public string? Currency { get; private set; }

    /// <summary>Why the call happened, see <see cref="UsageTriggers"/>.</summary>
    public string Trigger { get; private set; } = UsageTriggers.Route;

    public long TotalTokens => InputTokens + OutputTokens;

    public static AiUsageRecord Create(string userId, string capability, string providerKind, int? providerId, string model, bool external,
        long inputTokens, long outputTokens, TimeSpan duration, string outcome, DateTimeOffset at,
        decimal? cost = null, string? currency = null, string trigger = UsageTriggers.Route) => new()
    {
        UserId = Truncate(userId, UserIdLength),
        Capability = Truncate(capability, SettingsAggregate.CapabilityPolicy.CapabilityMaxLength),
        ProviderKind = Truncate(providerKind, AiProvider.KindMaxLength),
        ProviderId = providerId,
        Model = Truncate(model, AiProvider.ModelMaxLength),
        External = external,
        InputTokens = Math.Max(0, inputTokens),
        OutputTokens = Math.Max(0, outputTokens),
        DurationMs = (int)Math.Clamp(duration.TotalMilliseconds, 0, int.MaxValue),
        Outcome = Truncate(outcome, OutcomeMaxLength),
        At = at,
        Cost = cost is null ? null : Math.Max(0m, cost.Value),
        Currency = cost is null ? null : currency,
        Trigger = Truncate(trigger, UsageTriggers.MaxLength)
    };

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>Why a model call happened.</summary>
public static class UsageTriggers
{
    public const int MaxLength = 20;

    /// <summary>The capability's policy sent it there (local, or external by policy).</summary>
    public const string Route = "route";

    /// <summary>An editor asked for a Deep review (<c>ai.escalate</c>).</summary>
    public const string DeepReview = "deep-review";

    /// <summary>A local answer failed validation after its retry, and the policy (<c>local-then-external</c>) allowed one external try.</summary>
    public const string Escalation = "escalation";
}

/// <summary>How a model call ended.</summary>
public static class UsageOutcomes
{
    public const string Ok = "ok";
    public const string Invalid = "invalid";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

/// <summary>The usage records of one calendar month (UTC), for the budget and the usage page.</summary>
public sealed class UsageInMonthSpec : Specification<AiUsageRecord>
{
    public UsageInMonthSpec(DateTimeOffset monthStart, bool externalOnly = false)
    {
        var end = monthStart.AddMonths(1);
        Query.Where(u => u.At >= monthStart && u.At < end);
        if (externalOnly) Query.Where(u => u.External);
    }
}
