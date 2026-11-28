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

    public long TotalTokens => InputTokens + OutputTokens;

    public static AiUsageRecord Create(string userId, string capability, string providerKind, int? providerId, string model, bool external,
        long inputTokens, long outputTokens, TimeSpan duration, string outcome, DateTimeOffset at) => new()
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
        At = at
    };

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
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
