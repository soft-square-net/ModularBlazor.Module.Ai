using System.Text.Json;
using System.Text.Json.Nodes;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

/// <summary>
/// The part of a field's content schema that belongs to one value group, as the JSON Schema a model must answer with:
/// only the group's properties (those whose <c>x-group</c> is the group), every one of them required, nothing else
/// allowed. The platform's <c>x-*</c> annotations are removed (models and their JSON grammars do not need them); the
/// titles and descriptions stay, since they tell the model what each value is for.
/// </summary>
public static class GroupSchema
{
    public const string SeoGroup = "seo";

    /// <summary>The group's schema and its keys, in the field's order; null when the field has no value in the group.</summary>
    public static (JsonObject Schema, IReadOnlyList<string> Keys)? Extract(JsonElement contentSchema, string group)
    {
        if (contentSchema.ValueKind != JsonValueKind.Object
            || !contentSchema.TryGetProperty("properties", out var properties)
            || properties.ValueKind != JsonValueKind.Object)
            return null;

        var picked = new JsonObject();
        var keys = new List<string>();
        foreach (var property in properties.EnumerateObject())
        {
            if (!property.Value.TryGetProperty("x-group", out var g) || g.ValueKind != JsonValueKind.String || g.GetString() != group)
                continue;
            picked[property.Name] = WithoutAnnotations(JsonNode.Parse(property.Value.GetRawText())!);
            keys.Add(property.Name);
        }

        if (keys.Count == 0) return null;
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = picked,
            ["required"] = new JsonArray([.. keys.Select(k => (JsonNode)k)]),
            ["additionalProperties"] = false
        };
        return (schema, keys);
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
