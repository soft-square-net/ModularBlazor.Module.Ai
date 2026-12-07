using Ardalis.Specification;

namespace soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;

/// <summary>Whose scores a report holds: the model being replaced (<c>baseline</c>) or the adapter (<c>candidate</c>).</summary>
public static class EvalRoles
{
    public const string Baseline = "baseline";
    public const string Candidate = "candidate";
    public static bool IsKnown(string? role) => role is Baseline or Candidate;
}

/// <summary>
/// The scores of one model on the fixed eval set (A6), as the eval tool reports them: a baseline report for the model an adapter
/// would replace and a candidate report for the adapter, both on the same set (<see cref="EvalSetHash"/>). Reports are kept as
/// they came and never changed; the newest of each role for an adapter is the one the gate reads.
/// </summary>
public sealed class EvalRun : AggregateRoot<int>, ITenantOwned
{
    public const int NameLength = 160;

    private EvalRun() { } // EF Core

    public string TenantId { get; set; } = "";
    public int AdapterId { get; private set; }
    public string Role { get; private set; } = "";

    /// <summary>The model name that was evaluated.</summary>
    public string Model { get; private set; } = "";

    /// <summary>The eval set's name and the SHA-256 (hex) of its content: baseline and candidate must match.</summary>
    public string EvalSet { get; private set; } = "";
    public string EvalSetHash { get; private set; } = "";

    /// <summary>The scores per culture (JSON, <c>EvalScores</c> in the use cases).</summary>
    public string Scores { get; private set; } = "";

    public string ReportedBy { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }

    public static EvalRun Report(int adapterId, string role, string model, string evalSet, string evalSetHash, string scores, string by, DateTimeOffset now)
    {
        if (!EvalRoles.IsKnown(role)) throw new DomainException("An eval report is for the baseline or the candidate.");
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(evalSet) || string.IsNullOrWhiteSpace(evalSetHash))
            throw new DomainException("An eval report names the model and the eval set.");
        return new EvalRun
        {
            AdapterId = adapterId, Role = role, Model = model.Trim(), EvalSet = evalSet.Trim(), EvalSetHash = evalSetHash.Trim().ToLowerInvariant(),
            Scores = scores, ReportedBy = by, CreatedAt = now
        };
    }
}

/// <summary>An adapter's reports, newest first.</summary>
public sealed class EvalRunsOfAdapterSpec : Specification<EvalRun>
{
    public EvalRunsOfAdapterSpec(int adapterId) => Query.Where(e => e.AdapterId == adapterId).OrderByDescending(e => e.Id);
}
