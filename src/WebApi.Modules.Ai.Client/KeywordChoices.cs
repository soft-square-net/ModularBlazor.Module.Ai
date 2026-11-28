using System.Text.Json;
using System.Text.Json.Nodes;

namespace soft.square.net.WebApi.Modules.Ai.Client;

/// <summary>How one keyword name reads in the Assistant panel.</summary>
public enum KeywordRowState
{
    /// <summary>Keywords was not asked (not installed, or the user may not read it): the name is a hint.</summary>
    Hint,

    /// <summary>Keywords has no concept like it: the editor may add one in the picker.</summary>
    NoMatch,

    /// <summary>Keywords found concepts like it.</summary>
    Matched
}

/// <summary>One name the model proposed, and the concepts Keywords found for it (best first; the exact one marked).</summary>
public sealed record KeywordRow(string Label, KeywordRowState State, IReadOnlyList<KeywordChoice> Choices);

/// <summary>A concept the editor can tick: its id, name, type, and whether it has the very name proposed.</summary>
public sealed record KeywordChoice(int Id, string Name, string? Type, bool Exact);

/// <summary>
/// The Assistant panel's model of a <c>keywords</c> suggestion, kept out of the component so it can be tested:
/// the rows to show, the concepts that start ticked (only exact matches), the post's values with the ticked concepts
/// added (what DynamicFields' form opens with: a person still saves it), and the names for the Keywords picker.
/// Nothing here creates a concept or chooses one the editor did not tick.
/// </summary>
public static class KeywordChoices
{
    public static IReadOnlyList<KeywordRow> Rows(KeywordsPatch patch) =>
    [
        .. patch.Candidates.Select(c =>
        {
            if (patch.Matched != true) return new KeywordRow(c.Label, KeywordRowState.Hint, []);
            var matches = c.Matches ?? [];
            var choices = matches.Select((m, i) => new KeywordChoice(m.Id, m.Name, m.Type, i == 0 && c.Exact == true)).ToList();
            return new KeywordRow(c.Label, choices.Count == 0 ? KeywordRowState.NoMatch : KeywordRowState.Matched, choices);
        })
    ];

    /// <summary>The concepts ticked at first: the exact match of each name, nothing else.</summary>
    public static HashSet<int> Initial(KeywordsPatch patch) =>
        [.. Rows(patch).SelectMany(r => r.Choices).Where(c => c.Exact).Select(c => c.Id)];

    /// <summary>
    /// <paramref name="content"/> (the post's root values) with the <paramref name="ticked"/> concepts added to the first
    /// Keyword value: appended to a list (ids already there kept, none twice), or set on a single value that is empty.
    /// Unchanged without a Keyword value or ticks.
    /// </summary>
    public static JsonElement Into(JsonElement content, KeywordsPatch patch, IEnumerable<int> ticked)
    {
        var ids = ticked.Where(id => id > 0).Distinct().Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (ids.Count == 0 || patch.Fields is not { Count: > 0 } fields) return content;
        var field = fields[0];
        var values = content.ValueKind == JsonValueKind.Object ? JsonNode.Parse(content.GetRawText())!.AsObject() : new JsonObject();

        if (field.Multiple)
        {
            var list = values[field.Key] as JsonArray;
            var have = list?.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString() ?? "")
                .Where(s => s.Trim().Length > 0).ToList() ?? [];
            var next = new JsonArray([.. have.Select(s => (JsonNode?)JsonValue.Create(s))]);
            foreach (var id in ids.Where(id => !have.Contains(id))) next.Add(JsonValue.Create(id));
            values[field.Key] = next;
        }
        else if (values[field.Key] is not JsonValue current || !current.TryGetValue<string>(out var text) || text.Trim().Length == 0)
            values[field.Key] = JsonValue.Create(ids[0]);

        return JsonSerializer.SerializeToElement(values);
    }

    /// <summary>The names for the Keywords picker of each Keyword value (DynamicFields' <c>suggestions</c>: value key → names).</summary>
    public static Dictionary<string, string[]> Suggestions(KeywordsPatch patch)
    {
        string[] names = [.. patch.Candidates.Select(c => c.Label.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        return names.Length == 0 || patch.Fields is not { Count: > 0 } fields
            ? []
            : fields.ToDictionary(f => f.Key, _ => names);
    }
}
