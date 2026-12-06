using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Usage;

/// <summary>One line of the usage page: a capability served by one provider kind and model.</summary>
/// <param name="Escalations">Calls that were a Deep review or an escalation after a failed check (not the policy's own route).</param>
/// <param name="Cost">The estimated cost of the external calls in <paramref name="Currency"/> (provider prices at the time of each call); null: local, or no prices.</param>
public sealed record UsageLine(string Capability, string ProviderKind, string Model, bool External, int Calls, int Failed,
    long InputTokens, long OutputTokens, int AverageMs, int Escalations = 0, decimal? Cost = null, string? Currency = null);

/// <summary>The month's estimated external cost in one currency.</summary>
public sealed record CostTotal(string Currency, decimal Cost);

/// <summary>
/// A month's usage (UTC), by capability and model. <see cref="ExternalCost"/>: the estimated cost of external calls, per currency;
/// <see cref="ExternalCalls"/> counts them, <see cref="UnpricedExternalCalls"/> those with no price to estimate from.
/// </summary>
public sealed record UsageSummary(int Year, int Month, IReadOnlyList<UsageLine> Lines, long ExternalTokens,
    IReadOnlyList<CostTotal>? ExternalCost = null, int ExternalCalls = 0, int UnpricedExternalCalls = 0);

/// <summary>GET /usage?year=&amp;month=: the tenant's usage in one month (default: this one).</summary>
public sealed record GetUsageQuery(int? Year, int? Month) : IQuery<Result<UsageSummary>>;

public sealed class GetUsageHandler(IReadRepository<AiUsageRecord> usage, TimeProvider clock) : IQueryHandler<GetUsageQuery, Result<UsageSummary>>
{
    public async ValueTask<Result<UsageSummary>> Handle(GetUsageQuery query, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var year = query.Year ?? now.Year;
        var month = query.Month ?? now.Month;
        if (year is < 2000 or > 3000 || month is < 1 or > 12)
            return Result<UsageSummary>.Invalid(new ValidationError(nameof(query.Month), "Name a month (1 to 12) of a year."));

        var records = await usage.ListAsync(new UsageInMonthSpec(new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero)), ct);
        var lines = records
            .GroupBy(r => (r.Capability, r.ProviderKind, r.Model, r.External, Currency: r.Cost is null ? null : r.Currency))
            .Select(g => new UsageLine(g.Key.Capability, g.Key.ProviderKind, g.Key.Model, g.Key.External, g.Count(),
                g.Count(r => r.Outcome is UsageOutcomes.Failed or UsageOutcomes.Invalid),
                g.Sum(r => r.InputTokens), g.Sum(r => r.OutputTokens), (int)g.Average(r => r.DurationMs),
                g.Count(r => r.Trigger != UsageTriggers.Route), g.Key.Currency is null ? null : g.Sum(r => r.Cost ?? 0m), g.Key.Currency))
            .OrderBy(l => l.Capability).ThenBy(l => l.Model)
            .ToList();
        var external = records.Where(r => r.External).ToList();
        var cost = external.Where(r => r.Cost is not null && r.Currency is not null)
            .GroupBy(r => r.Currency!).Select(g => new CostTotal(g.Key, g.Sum(r => r.Cost!.Value))).OrderBy(c => c.Currency).ToList();
        return new UsageSummary(year, month, lines, external.Sum(r => r.TotalTokens), cost, external.Count, external.Count(r => r.Cost is null));
    }
}
