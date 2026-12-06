using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Compose;

/// <summary>One text value of a field: the key, its title, and whether it is rich text.</summary>
public sealed record TextValueShape(string Key, string Label, bool RichText, bool Required, int? MaxLength);

/// <summary>
/// The values of a field's content schema the assistant may write: a single plain Text value (a string with no format, pattern,
/// choices, reference or lookup) or a RichText value (<c>contentMediaType: text/html</c>). Lists, numbers, dates, choices,
/// references (keywords, files, categories, people) and lookups are never written: they are chosen with their pickers.
/// </summary>
public static class TextSchema
{
    public static IReadOnlyList<TextValueShape> Values(JsonElement contentSchema)
    {
        if (contentSchema.ValueKind != JsonValueKind.Object
            || !contentSchema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return [];
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (contentSchema.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.Array)
            foreach (var key in r.EnumerateArray()) if (key.GetString() is { } k) required.Add(k);

        var found = new List<TextValueShape>();
        foreach (var property in properties.EnumerateObject())
        {
            var schema = property.Value;
            if (schema.ValueKind != JsonValueKind.Object || Has(schema, "x-reference") || Has(schema, "x-lookup")) continue;
            if (!schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "string") continue;
            var rich = schema.TryGetProperty("contentMediaType", out var media) && media.GetString() == "text/html";
            if (!rich && (Has(schema, "format") || Has(schema, "pattern") || Has(schema, "enum") || Has(schema, "contentMediaType"))) continue;
            var label = schema.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } title
                ? title : property.Name;
            int? max = schema.TryGetProperty("maxLength", out var m) && m.TryGetInt32(out var n) ? n : null;
            found.Add(new TextValueShape(property.Name, label, rich, required.Contains(property.Name), max));
        }
        return found;
    }

    private static bool Has(JsonElement schema, string name) => schema.TryGetProperty(name, out _);
}
