using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Training;

/// <summary>One culture's scores on the eval set, as the eval tool reports them (rates 0..1, latency in seconds).</summary>
public sealed record CultureScores(int N, double SchemaPass, double LengthPass, double KeywordF1, double P95Seconds);

/// <summary>The outcome of the promotion gate: <see cref="Failures"/> says in words what a candidate missed (empty when it passed).</summary>
public sealed record GateResult(bool Passed, IReadOnlyList<string> Failures);

/// <summary>
/// The promotion gate (A6): a candidate adapter is promoted only if, on the same fixed eval set and in <i>every</i> culture, it
/// is not worse than the model it replaces on the schema pass rate and the length rules, better on keyword F1 by
/// <see cref="GateOptions.MinKeywordF1Gain"/>, and not slower than <see cref="GateOptions.MaxP95Ratio"/> times the baseline's p95.
/// It also refuses reports that cannot be compared (another set, other models, too few posts). Pure: no database, no clock.
/// </summary>
public static class TrainingGate
{
    private const double Tolerance = 1e-9;

    public static GateResult Evaluate(EvalRun? baseline, EvalRun? candidate, AdapterVersion adapter, string baselineModel, GateOptions options)
    {
        var failures = new List<string>();
        if (baseline is null) failures.Add("There is no baseline eval report.");
        if (candidate is null) failures.Add("There is no candidate eval report.");
        if (baseline is null || candidate is null) return new GateResult(false, failures);

        if (candidate.Model != adapter.ServingModel) failures.Add($"The candidate report is for '{candidate.Model}', not '{adapter.ServingModel}'.");
        if (baseline.Model != baselineModel) failures.Add($"The baseline report is for '{baseline.Model}', but the model being replaced is '{baselineModel}'.");
        if (baseline.EvalSetHash != candidate.EvalSetHash) failures.Add("The two reports are not on the same eval set.");
        if (failures.Count > 0) return new GateResult(false, failures);

        var b = Parse(baseline.Scores);
        var c = Parse(candidate.Scores);
        if (b is not { Count: > 0 } || c is null) return new GateResult(false, ["An eval report could not be read."]);

        foreach (var (culture, was) in b.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!c.TryGetValue(culture, out var now)) { failures.Add($"{culture}: the candidate report has no scores."); continue; }
            if (was.N < options.MinEvalPerCulture) failures.Add($"{culture}: the eval set has {was.N} posts, at least {options.MinEvalPerCulture} are needed.");
            if (now.N != was.N) failures.Add($"{culture}: the reports cover {now.N} and {was.N} posts.");
            if (now.SchemaPass < was.SchemaPass - Tolerance) failures.Add($"{culture}: schema pass {now.SchemaPass:0.###} is below the baseline's {was.SchemaPass:0.###}.");
            if (now.LengthPass < was.LengthPass - Tolerance) failures.Add($"{culture}: length rules {now.LengthPass:0.###} are below the baseline's {was.LengthPass:0.###}.");
            if (now.KeywordF1 < was.KeywordF1 + options.MinKeywordF1Gain - Tolerance)
                failures.Add($"{culture}: keyword F1 {now.KeywordF1:0.###} is not at least {options.MinKeywordF1Gain:0.###} above the baseline's {was.KeywordF1:0.###}.");
            if (now.P95Seconds > Math.Max(was.P95Seconds, 0.1) * options.MaxP95Ratio + Tolerance)
                failures.Add($"{culture}: p95 {now.P95Seconds:0.##} s is more than {options.MaxP95Ratio:0.##} times the baseline's {was.P95Seconds:0.##} s.");
        }

        return new GateResult(failures.Count == 0, failures);
    }

    public static Dictionary<string, CultureScores>? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, CultureScores>>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    public static string Serialize(IReadOnlyDictionary<string, CultureScores> scores) => JsonSerializer.Serialize(scores, JsonSerializerOptions.Web);
}
