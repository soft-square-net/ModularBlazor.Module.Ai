using System.Text.Json;
using System.Text.Json.Nodes;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

/// <summary>
/// One value group of a field (e.g. <c>seo</c>) as the model sees it.
/// </summary>
/// <param name="Schema">The JSON Schema the model answers with: every property required, nothing else allowed.</param>
/// <param name="Keys">The group's values the model writes (text, numbers, choices).</param>
/// <param name="KeywordKeys">The group's Keyword values (Keywords concept ids). The model proposes labels for them in
/// <see cref="GroupSchema.KeywordLabels"/>; the editor chooses the concepts with the Keywords lookup.</param>
/// <param name="ChosenKeys">Every value of the group that is only chosen with a lookup or a picker, never written:
/// keywords, files (assets), categories (terms) and lookup values. <see cref="KeywordKeys"/> is a part of it.</param>
public sealed record GroupShape(JsonObject Schema, IReadOnlyList<string> Keys, IReadOnlyList<string> KeywordKeys, IReadOnlyList<string> ChosenKeys);

/// <summary>
/// Reads a value group out of a field's content schema (the properties whose <c>x-group</c> is the group).
/// <para>
/// Values that point at something by id are left out of the model's schema: references (<c>x-reference</c>: keyword,
/// asset, term) and lookups (<c>x-lookup</c>). They are chosen with the owning module's lookup or picker, in the
/// DynamicFields editor, never typed and never written by a model (it would invent ids that only a length check sees).
/// Keyword values get one list of labels instead (<see cref="KeywordLabels"/>), shown to the editor as candidates.
/// </para>
/// <para>The platform's <c>x-*</c> annotations are removed from what the model sees; titles, descriptions and limits stay.</para>
/// </summary>
public static class GroupSchema
{
    public const string SeoGroup = "seo";

    /// <summary>The model's property for keyword labels (never a value of the field).</summary>
    public const string KeywordLabels = "keywordLabels";

    public const int MaxKeywordLabels = 8;
    public const int MaxKeywordLabelLength = 60;

    /// <summary>The group's shape; null when the group has nothing the model can propose.</summary>
    public static GroupShape? Extract(JsonElement contentSchema, string group)
    {
        if (contentSchema.ValueKind != JsonValueKind.Object
            || !contentSchema.TryGetProperty("properties", out var properties)
            || properties.ValueKind != JsonValueKind.Object)
            return null;

        var picked = new JsonObject();
        var keys = new List<string>();
        var keywordKeys = new List<string>();
        var chosenKeys = new List<string>();
        foreach (var property in properties.EnumerateObject())
        {
            if (!property.Value.TryGetProperty("x-group", out var g) || g.ValueKind != JsonValueKind.String || g.GetString() != group)
                continue;
            var (reference, lookup) = PointsAt(property.Value);
            if (reference is not null || lookup)
            {
                chosenKeys.Add(property.Name);
                if (reference == "keyword" && !lookup) keywordKeys.Add(property.Name);
                continue;
            }
            picked[property.Name] = WithoutAnnotations(JsonNode.Parse(property.Value.GetRawText())!);
            keys.Add(property.Name);
        }

        if (keywordKeys.Count > 0)
            picked[KeywordLabels] = new JsonObject
            {
                ["type"] = "array",
                ["title"] = "Keywords",
                ["description"] = "The people, places, organizations and topics the post is about, most important first, each as a short name.",
                ["items"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = MaxKeywordLabelLength },
                ["maxItems"] = MaxKeywordLabels
            };

        if (picked.Count == 0) return null;
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = picked,
            ["required"] = new JsonArray([.. picked.Select(p => (JsonNode)p.Key)]),
            ["additionalProperties"] = false
        };
        return new GroupShape(schema, keys, keywordKeys, chosenKeys);
    }

    /// <summary>The keys of every Keyword value (<c>x-reference: keyword</c>, not a lookup) of a content schema, in any group.</summary>
    public static IReadOnlyList<string> KeywordKeysOf(JsonElement contentSchema)
    {
        if (contentSchema.ValueKind != JsonValueKind.Object
            || !contentSchema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return [];
        return [.. properties.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Object && PointsAt(p.Value) is ("keyword", false))
            .Select(p => p.Name)];
    }

    /// <summary>The values of <paramref name="keys"/> in <paramref name="content"/> (missing ones left out).</summary>
    public static JsonObject Pick(JsonElement content, IReadOnlyList<string> keys)
    {
        var picked = new JsonObject();
        if (content.ValueKind != JsonValueKind.Object) return picked;
        foreach (var key in keys)
            if (content.TryGetProperty(key, out var value))
                picked[key] = JsonNode.Parse(value.GetRawText());
        return picked;
    }

    /// <summary><paramref name="content"/> with the values of <paramref name="proposed"/> put in (only the given keys).</summary>
    public static JsonElement Merge(JsonElement content, JsonObject proposed, IReadOnlyList<string> keys)
    {
        var merged = content.ValueKind == JsonValueKind.Object ? JsonNode.Parse(content.GetRawText())!.AsObject() : [];
        foreach (var key in keys)
            if (proposed.TryGetPropertyValue(key, out var value))
                merged[key] = value?.DeepClone();
        return JsonSerializer.SerializeToElement(merged);
    }

    /// <summary>The keyword labels of an answer: trimmed, without duplicates (ignoring case), at most <see cref="MaxKeywordLabels"/>.</summary>
    public static IReadOnlyList<string> Labels(JsonObject answer)
    {
        if (!answer.TryGetPropertyValue(KeywordLabels, out var node) || node is not JsonArray list) return [];
        return [.. list.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "")
            .Where(s => s.Length is > 0 and <= MaxKeywordLabelLength)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxKeywordLabels)];
    }

    /// <summary>The title of each written key in the group's schema (keys without a title are left out).</summary>
    public static IReadOnlyDictionary<string, string> Titles(GroupShape group)
    {
        var titles = new Dictionary<string, string>();
        if (group.Schema["properties"] is not JsonObject properties) return titles;
        foreach (var key in group.Keys)
            if (properties[key]?["title"] is JsonValue v && v.TryGetValue<string>(out var title) && !string.IsNullOrWhiteSpace(title))
                titles[key] = title;
        return titles;
    }

    /// <summary>What a value points at: its <c>x-reference</c> (on the value or its items), and whether it is a lookup.</summary>
    private static (string? Reference, bool Lookup) PointsAt(JsonElement value)
    {
        string? reference = null;
        var lookup = false;
        var parts = value.TryGetProperty("items", out var items) ? new[] { value, items } : [value];
        foreach (var part in parts)
        {
            if (part.ValueKind != JsonValueKind.Object) continue;
            if (part.TryGetProperty("x-reference", out var r) && r.ValueKind == JsonValueKind.String) reference ??= r.GetString();
            if (part.TryGetProperty("x-lookup", out _)) lookup = true;
        }
        return (reference, lookup);
    }

    private static JsonNode WithoutAnnotations(JsonNode node)
    {
        if (node is JsonObject o)
        {
            foreach (var name in o.Select(p => p.Key).Where(k => k.StartsWith("x-", StringComparison.Ordinal)).ToList()) o.Remove(name);
            foreach (var (_, child) in o.ToList()) if (child is not null) WithoutAnnotations(child);
        }
        else if (node is JsonArray a)
            foreach (var child in a) if (child is not null) WithoutAnnotations(child);
        return node;
    }
}
