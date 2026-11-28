using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Usage;

/// <summary>One line of the usage page: a capability served by one provider kind and model.</summary>
public sealed record UsageLine(string Capability, string ProviderKind, string Model, bool External, int Calls, int Failed,
    long InputTokens, long OutputTokens, int AverageMs);

/// <summary>A month's usage (UTC), by capability and model.</summary>
public sealed record UsageSummary(int Year, int Month, IReadOnlyList<UsageLine> Lines, long ExternalTokens);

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
            .GroupBy(r => (r.Capability, r.ProviderKind, r.Model, r.External))
            .Select(g => new UsageLine(g.Key.Capability, g.Key.ProviderKind, g.Key.Model, g.Key.External, g.Count(),
                g.Count(r => r.Outcome is UsageOutcomes.Failed or UsageOutcomes.Invalid),
                g.Sum(r => r.InputTokens), g.Sum(r => r.OutputTokens), (int)g.Average(r => r.DurationMs)))
            .OrderBy(l => l.Capability).ThenBy(l => l.Model)
            .ToList();
        return new UsageSummary(year, month, lines, records.Where(r => r.External).Sum(r => r.TotalTokens));
    }
}
