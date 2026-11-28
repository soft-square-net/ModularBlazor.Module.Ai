using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

/// <summary>The body of Keywords' <c>POST /api/keywords/concepts/match</c>: at most 20 names, the language to show names in.</summary>
public sealed record ConceptMatchRequest(IReadOnlyList<string> Terms, string Language, string? Type = null);

/// <summary>One term's answer: whether a concept has that very name (<see cref="Exact"/>), and the concepts like it, best first.</summary>
public sealed record TermMatch(string Term, bool Exact, IReadOnlyList<ConceptMatch> Matches);

/// <summary>
/// Looks keyword names up in the Keywords module, as the caller (permission <c>keywords.read</c>, the caller's tenant).
/// Keywords is optional: when it is not installed, not reachable or refuses the caller, the answer is null and the names
/// stay hints. Nothing is ever created.
/// </summary>
public interface IKeywordMatcher
{
    Task<IReadOnlyList<TermMatch>?> MatchAsync(ConceptMatchRequest request, CallerCredentials caller, CancellationToken ct);
}

/// <summary>
/// The mapping between the model's keyword names and Keywords' matches (pure, so it is tested without a server):
/// <see cref="Request"/> turns candidates into one match request, <see cref="Apply"/> puts the answer back on the
/// candidates. A match is never chosen here: the patch carries no concept ids; the panel shows the matches and the editor
/// chooses in DynamicFields' form and the Keywords picker.
/// </summary>
public static class KeywordMatching
{
    /// <summary>What one <c>POST /concepts/match</c> takes.</summary>
    public const int MaxTerms = 20;

    /// <summary>The terms to match (trimmed, no duplicates ignoring case, at most <see cref="MaxTerms"/>); null when there are none.</summary>
    public static ConceptMatchRequest? Request(IReadOnlyList<KeywordCandidate> candidates, string culture)
    {
        var terms = candidates.Select(c => c.Label.Trim()).Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxTerms).ToList();
        return terms.Count == 0 ? null : new ConceptMatchRequest(terms, culture);
    }

    /// <summary>
    /// The candidates with their matches. <paramref name="answer"/> null (Keywords missing): the candidates as they are and
    /// <c>Matched: false</c>. A term the answer does not mention gets no matches; matches are kept best first, at most five.
    /// </summary>
    public static KeywordsPatch Apply(IReadOnlyList<KeywordCandidate> candidates, IReadOnlyList<KeywordValue> fields,
        IReadOnlyList<TermMatch>? answer)
    {
        if (answer is null) return new KeywordsPatch([], candidates, fields, Matched: false);
        var byTerm = new Dictionary<string, TermMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in answer)
            if (!string.IsNullOrWhiteSpace(match.Term)) byTerm.TryAdd(match.Term.Trim(), match);

        var matched = candidates.Select(c =>
        {
            if (!byTerm.TryGetValue(c.Label.Trim(), out var m)) return c with { Matches = [], Exact = false };
            var concepts = (m.Matches ?? []).Where(x => x.Id > 0).OrderByDescending(x => x.Score).Take(5).ToList();
            return c with { Matches = concepts, Exact = m.Exact && concepts.Count > 0 };
        }).ToList();
        return new KeywordsPatch([], matched, fields, Matched: true);
    }

    /// <summary>The group's Keyword values, and whether each holds a list (an array) or one concept.</summary>
    public static IReadOnlyList<KeywordValue> Fields(JsonElement contentSchema, IReadOnlyList<string> keywordKeys)
    {
        var fields = new List<KeywordValue>();
        var properties = contentSchema.ValueKind == JsonValueKind.Object && contentSchema.TryGetProperty("properties", out var p) ? p : default;
        foreach (var key in keywordKeys)
        {
            var multiple = properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(key, out var value)
                           && value.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "array";
            fields.Add(new KeywordValue(key, multiple));
        }
        return fields;
    }
}
