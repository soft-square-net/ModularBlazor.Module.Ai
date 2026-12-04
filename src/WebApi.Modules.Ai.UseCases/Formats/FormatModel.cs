using System.Text.Json;
using System.Text.Json.Nodes;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Formats;

/// <summary>
/// One value of a post kind's root field, as the format job needs it: its key, label, DynamicFields kind (<c>Text</c>,
/// <c>RichText</c>, <c>Asset</c>, ...), its schema.org property (the SEO roles hang on it) and its value group.
/// </summary>
public sealed record KindProperty(string Key, string Label, string Kind, string? SchemaProperty, bool Multiple = false, string? Group = null);

/// <summary>A child field the kind allows (a child rule), and the schema.org property it fills (<c>articleBody</c>, ...).</summary>
public sealed record KindChild(string FieldKey, string? SchemaProperty);

/// <summary>
/// A post kind as DynamicFields publishes it (<c>GET /fields/{key}/versions/{n}</c>, its <c>field</c> snapshot): the
/// root field's key and version, title, schema.org type, values and allowed children.
/// </summary>
public sealed record KindShape(string Key, int Version, string Title, string SchemaType, IReadOnlyList<KindProperty> Properties,
    IReadOnlyList<KindChild> Children)
{
    public KindProperty? Property(string key) => Properties.FirstOrDefault(p => p.Key == key);

    /// <summary>
    /// The values a page shows, offered to the model: every value except those only for search and sharing (the
    /// <c>seo</c> group's own, without a schema.org property) and members (user ids), as DynamicFields' starter layout.
    /// </summary>
    public IReadOnlyList<KindProperty> Shown =>
        [.. Properties.Where(p => !(p.Group == "seo" && p.SchemaProperty is null) && !string.Equals(p.Kind, "User", StringComparison.OrdinalIgnoreCase))];

    /// <summary>A field snapshot (DynamicFields' <c>FieldSnapshot</c> JSON) as a <see cref="KindShape"/>.</summary>
    public static KindShape FromSnapshot(JsonElement field)
    {
        static string? S(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        var properties = new List<KindProperty>();
        if (field.TryGetProperty("properties", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var p in ps.EnumerateArray())
            {
                var kind = p.GetProperty("kind");
                properties.Add(new KindProperty(
                    S(p, "key") ?? throw new KeyNotFoundException("key"),
                    S(p, "label") ?? S(p, "key")!,
                    kind.ValueKind == JsonValueKind.String ? kind.GetString()! : KindName(kind.GetInt32()),
                    S(p, "schemaProperty"),
                    p.TryGetProperty("multiple", out var m) && m.ValueKind == JsonValueKind.True,
                    S(p, "group")));
            }
        var children = new List<KindChild>();
        if (field.TryGetProperty("children", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var c in cs.EnumerateArray())
                if (S(c, "fieldKey") is { Length: > 0 } childKey) children.Add(new KindChild(childKey, S(c, "schemaProperty")));

        return new KindShape(S(field, "key") ?? throw new KeyNotFoundException("key"), field.GetProperty("version").GetInt32(),
            S(field, "title") ?? "", S(field, "schemaType") ?? "Thing", properties, children);
    }

    /// <summary>DynamicFields' <c>PropertyKind</c> by number (it travels by name; this is for an older host's numbers).</summary>
    private static string KindName(int value) =>
        ((string[])["Text", "RichText", "Integer", "Decimal", "Boolean", "Date", "DateTime", "Url", "Choice", "Asset", "Keyword", "Term", "Lookup", "User"])
        .ElementAtOrDefault(value) ?? "Text";
}

/// <summary>A display of a field as DynamicFields lists it (<c>GET /fields/{key}/displays</c>).</summary>
public sealed record DisplaySummary(string Key, IReadOnlyDictionary<string, string> Title, int LatestRevision, bool HasDraftChanges,
    DateTimeOffset UpdatedAt, int Version);

/// <summary>One display's trees (<c>GET /fields/{key}/displays/{display}</c>, a revision or the draft).</summary>
public sealed record DisplayTreesOf(string Key, IReadOnlyDictionary<string, string> Title, bool IsDraft, int Revision, JsonObject Trees);

/// <summary>What DynamicFields answered to a draft save: saved (with its warnings), or refused with its issues.</summary>
public sealed record DisplaySaveResult(bool Saved, bool Conflict, IReadOnlyList<FieldIssue> Issues, int Version);

/// <summary>The post kinds' fields in DynamicFields, as the caller.</summary>
public interface IKindReader
{
    /// <summary>The kind's newest published version (or <paramref name="version"/>); null when there is no such field.</summary>
    Task<KindShape?> GetAsync(string fieldKey, int? version, CallerCredentials caller, CancellationToken ct);
}

/// <summary>DynamicFields' displays, as the caller (their permissions apply: saving needs <c>dynamicfields.displays</c>).</summary>
public interface IDisplayCatalog
{
    /// <summary>The field's displays; empty when it has none.</summary>
    Task<IReadOnlyList<DisplaySummary>> ListAsync(string fieldKey, CallerCredentials caller, CancellationToken ct);

    /// <summary>One display's newest published revision, or its draft (<paramref name="draft"/>); null when there is none.</summary>
    Task<DisplayTreesOf?> GetAsync(string fieldKey, string key, bool draft, CallerCredentials caller, CancellationToken ct);

    /// <summary>
    /// <c>PUT /fields/{key}/displays/{display}/draft</c> with <paramref name="version"/> (0 creates the display). Never
    /// publishes. A 400 comes back as issues (nothing saved), a 409 as a conflict.
    /// </summary>
    Task<DisplaySaveResult> SaveDraftAsync(string fieldKey, string key, int version, IReadOnlyDictionary<string, string> title, JsonObject trees,
        CallerCredentials caller, CancellationToken ct);
}

/// <summary>
/// The features of a post that decide which arrangement suits it: counts and buckets only, never its text (they are
/// stored with the proposal for training). Read from Content's <c>GET /posts/{id}</c>.
/// </summary>
public sealed record PostFeatures(string Kind, string? CategoryId, int Words, int Images, int Videos, int Audio, int Galleries, int Quotes,
    int Sections, string Culture)
{
    /// <summary>The words bucket: <c>short</c> (under 300), <c>medium</c> (under 1000), <c>long</c>.</summary>
    public string Length => Words < 300 ? "short" : Words < 1000 ? "medium" : "long";

    /// <summary>The features as stored with a proposal: numbers, the bucket and the category id.</summary>
    public string ToJson() => JsonSerializer.Serialize(new
    {
        kind = Kind, category = CategoryId, words = Words, length = Length, images = Images, videos = Videos, audio = Audio,
        galleries = Galleries, quotes = Quotes, sections = Sections, culture = Culture
    }, JsonSerializerOptions.Web);

    /// <summary>
    /// The features of a post in Content's detail JSON: the words of every text value (the root's and its nodes'), and
    /// the nodes and shared contents by their field (<c>schemaId</c> / <c>fieldKey</c>: images, videos, audio, galleries,
    /// quotes, sections), plus root video/audio values.
    /// </summary>
    public static PostFeatures Read(JsonElement post, string culture)
    {
        var kind = "";
        string? category = null;
        int words = 0, images = 0, videos = 0, audio = 0, galleries = 0, quotes = 0, sections = 0;

        void CountField(string? field)
        {
            if (string.IsNullOrEmpty(field)) return;
            var f = field.ToLowerInvariant();
            if (f.Contains("gallery")) galleries++;
            else if (f.Contains("image") || f.Contains("photo")) images++;
            else if (f.Contains("video")) videos++;
            else if (f.Contains("audio") || f.Contains("podcast")) audio++;
            else if (f.Contains("quote")) quotes++;
            else if (f.Contains("section")) sections++;
        }

        void Words(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.String when value.GetString() is { } s && !Uri.IsWellFormedUriString(s, UriKind.Absolute):
                    words += SeoPrompt.Clean(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetter));
                    break;
                case JsonValueKind.Array:
                    foreach (var item in value.EnumerateArray()) Words(item);
                    break;
                case JsonValueKind.Object:
                    foreach (var p in value.EnumerateObject()) Words(p.Value);
                    break;
            }
        }

        void Node(JsonElement node)
        {
            if (node.ValueKind != JsonValueKind.Object) return;
            CountField(Str(node, "schemaId") ?? Str(node, "fieldKey"));
            if (node.TryGetProperty("content", out var content)) Words(content);
            if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                foreach (var child in children.EnumerateArray()) Node(child);
        }

        if (post.ValueKind == JsonValueKind.Object)
        {
            category = Str(post, "categoryId") is { Length: > 0 } c ? c : null;
            if (post.TryGetProperty("document", out var document) && document.ValueKind == JsonValueKind.Object)
            {
                kind = Str(document, "schemaId") ?? "";
                if (document.TryGetProperty("content", out var root) && root.ValueKind == JsonValueKind.Object)
                {
                    Words(root);
                    foreach (var p in root.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 })
                        {
                            if (p.Name is "video" or "embedUrl") videos++;
                            else if (p.Name is "audio") audio++;
                        }
                }
                if (document.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                    foreach (var child in children.EnumerateArray()) Node(child);
            }
            if (post.TryGetProperty("contents", out var contents) && contents.ValueKind == JsonValueKind.Array)
                foreach (var item in contents.EnumerateArray()) Node(item);
        }

        return new PostFeatures(kind, category, words, images, videos, audio, galleries, quotes, sections, culture);
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>Reads a post's features from Content, as the caller; null when the post does not exist or is not theirs to see.</summary>
public interface IPostFeatureReader
{
    Task<PostFeatures?> GetAsync(int postId, string culture, CallerCredentials caller, CancellationToken ct);
}

/// <summary>
/// Checks a display draft of a post kind without saving it: DynamicFields' rules, a page display's SEO roles as errors
/// (as when it is published). DynamicFields' dry run (<c>POST …/displays/{display}/check?publishing=true</c>) is asked by the infrastructure; the module's copy of
/// the rules (<see cref="LocalDisplayChecker"/>) is the fallback. Either way <c>PUT …/draft</c> stays the final word.
/// </summary>
public interface IDisplayChecker
{
    /// <summary>The issues of <paramref name="trees"/> as display <paramref name="displayKey"/> of <paramref name="kind"/>, warnings included.</summary>
    Task<IReadOnlyList<TreeIssue>> CheckAsync(KindShape kind, string displayKey, IReadOnlyDictionary<string, string> title, JsonObject trees,
        CallerCredentials caller, CancellationToken ct);
}

/// <summary>The module's copy of DynamicFields' display rules (<see cref="DisplayTreeCheck"/>): no call is made.</summary>
public sealed class LocalDisplayChecker : IDisplayChecker
{
    public static LocalDisplayChecker Instance { get; } = new();

    public Task<IReadOnlyList<TreeIssue>> CheckAsync(KindShape kind, string displayKey, IReadOnlyDictionary<string, string> title, JsonObject trees,
        CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult(DisplayTreeCheck.Check(kind, displayKey, trees));
}
