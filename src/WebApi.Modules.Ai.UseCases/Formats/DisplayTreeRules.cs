using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Formats;

/// <summary>
/// DynamicFields' display model as the format job needs it: node kinds, what a value can be shown as per property kind,
/// the style vocabulary, the SEO roles and the limits. A copy of <c>DisplayNodeKinds</c>, <c>StyleVocabulary</c>,
/// <c>SchemaOrgCatalog.SeoRoles</c> and <c>DisplayRules</c>' limits in DynamicFields (Module.Ai does not reference
/// DynamicFields' assemblies); change them together. DynamicFields' own check, when the draft is saved, stays the final
/// word.
/// </summary>
public static partial class DisplayModel
{
    public const string Stack = "stack", Row = "row", Grid = "grid", Media = "media", Divider = "divider", Link = "link";
    public const string Value = "value", Children = "children", Text = "text";

    public static IReadOnlyList<string> Kinds { get; } = [Stack, Row, Grid, Media, Divider, Link, Value, Children, Text];

    /// <summary>Kinds that hold nested nodes.</summary>
    public static IReadOnlySet<string> Nesting { get; } = new HashSet<string>([Stack, Row, Grid, Media, Link], StringComparer.Ordinal);

    public const int MaxNodes = 200;
    public const int MaxDepth = 12;
    public const int TextMaxLength = 500;
    public const int TitleMaxLength = 120;
    public const int MaxChildrenLimit = 100;
    public const int MaxConditionDepth = 6;

    /// <summary>The start of a format's display key (a page display other than <c>full</c>).</summary>
    public const string FormatPrefix = "full-";

    public const string StandardKey = "full";

    /// <summary>What a value node may show a property as, per its DynamicFields kind; the first is the plain choice.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AsFor { get; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
    {
        ["Text"] = ["text", "heading", "badge"],
        ["RichText"] = ["rich", "excerpt"],
        ["Integer"] = ["number", "rating"],
        ["Decimal"] = ["number", "rating"],
        ["Date"] = ["date"],
        ["DateTime"] = ["date"],
        ["Boolean"] = ["badge"],
        ["Asset"] = ["image", "video", "audio", "download"],
        ["Keyword"] = ["tags", "chips"],
        ["Term"] = ["tags", "chips"],
        ["Url"] = ["link", "embed"],
        ["Choice"] = ["text", "badge"],
        ["Lookup"] = ["text", "badge"],
        ["User"] = ["byline"]
    };

    /// <summary>The style tokens and their values (DynamicFields' <c>StyleVocabulary</c>).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Tokens { get; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["width"] = ["content", "wide", "full", "half", "third"],
        ["align"] = ["start", "center", "end"],
        ["spacing"] = ["none", "sm", "md", "lg", "xl"],
        ["tone"] = ["default", "muted", "accent", "inverse"],
        ["size"] = ["sm", "md", "lg", "xl"],
        ["level"] = ["h1", "h2", "h3", "h4", "h5", "h6"],
        ["aspect"] = ["auto", "1-1", "4-3", "3-2", "16-9", "21-9", "3-4", "9-16"],
        ["columns"] = ["1", "2", "3", "4", "5", "6", "12"],
        ["layout"] = ["standard", "wide", "full"]
    };

    public static IReadOnlyList<string> Breakpoints { get; } = ["base", "sm", "md", "lg", "xl"];

    /// <summary>An SEO role and the schema.org properties that carry it.</summary>
    public sealed record SeoRole(string Name, IReadOnlyList<string> Properties);

    /// <summary>The roles every page display (<c>full</c>, <c>full-…</c>) shows in every tree.</summary>
    public static IReadOnlyList<SeoRole> SeoRoles { get; } =
    [
        new("title", ["headline", "name"]),
        new("lead image", ["image", "thumbnailUrl"]),
        new("byline", ["author"]),
        new("date", ["datePublished", "dateModified"])
    ];

    /// <summary>Image aspect options a value node may take (<c>options.aspect</c>), and date formats (<c>options.format</c>).</summary>
    public static IReadOnlyList<string> AspectOptions { get; } = ["16:9", "4:3", "3:2", "1:1", "21:9", "3:4"];

    public static IReadOnlyList<string> DateFormats { get; } = ["short", "long", "relative"];

    [GeneratedRegex("^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]*$")]
    private static partial Regex IdPattern();

    public static bool IsKey(string? key) => key is { Length: > 0 and <= 64 } && KeyPattern().IsMatch(key);

    public static bool IsId(string? id) => id is { Length: > 0 and <= 64 } && IdPattern().IsMatch(id);

    /// <summary>Whether a display key is a page display: <c>full</c> or <c>full-…</c>.</summary>
    public static bool IsPageKey(string? key) =>
        key == StandardKey || (key is { Length: > 5 } && key.StartsWith(FormatPrefix, StringComparison.Ordinal));

    /// <summary>For each role the kind carries, the property keys that carry it (a kind without a role carrier has no such role).</summary>
    public static IReadOnlyList<(SeoRole Role, IReadOnlySet<string> Carriers)> RolesOf(KindShape kind) =>
    [
        .. SeoRoles.Select(r => (Role: r, Carriers: (IReadOnlySet<string>)kind.Properties
                .Where(p => p.SchemaProperty is { } s && r.Properties.Contains(s)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal)))
            .Where(x => x.Carriers.Count > 0)
    ];

    /// <summary>
    /// A display key for a format name: <c>full-</c> and the name in lowercase words joined by '-' (<c>Photo first</c> →
    /// <c>full-photo-first</c>); null when nothing usable is left. Never <c>full</c> itself (the Standard format is the editor's).
    /// </summary>
    public static string? FormatKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var text = name.Trim().ToLowerInvariant();
        if (text.StartsWith(FormatPrefix, StringComparison.Ordinal)) text = text[FormatPrefix.Length..];
        var words = Regex.Split(text, "[^a-z0-9]+").Where(w => w.Length > 0).ToList();
        while (words.Count > 0 && !char.IsLetter(words[0][0])) words.RemoveAt(0);
        if (words.Count == 0) return null;
        var key = FormatPrefix + string.Join("-", words);
        if (key.Length > 48) key = key[..48].TrimEnd('-');
        return IsKey(key) ? key : null;
    }

    /// <summary><paramref name="key"/>, or with <c>-2</c>, <c>-3</c>... when a display of that key exists.</summary>
    public static string Unique(string key, IEnumerable<string> existing)
    {
        var taken = existing.ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(key)) return key;
        for (var n = 2; ; n++)
            if (!taken.Contains($"{key}-{n}")) return $"{key}-{n}";
    }
}

/// <summary>
/// The JSON Schema the model answers with: a format's name, its title in English and Arabic, the reasons for it (in the
/// post's language) and one display tree, built from the kind itself: node kinds, the kind's property keys, the
/// <c>as</c> choices its property kinds allow, the style tokens and the child fields it allows. Nesting is written out
/// level by level (no <c>$ref</c>), down to <see cref="SchemaDepth"/>, which local structured-output grammars handle.
/// The schema keeps the answer in the right shape; <see cref="DisplayTreeCheck"/> checks what a schema cannot say (an
/// <c>as</c> that fits <i>this</i> property, the SEO roles).
/// </summary>
public static class DisplayTreeSchema
{
    public const int SchemaDepth = 5;

    /// <summary>
    /// Nodes above this depth (the root is depth 1: the page node) get every setting; deeper nodes a lean shape: no options,
    /// words or child filters, and only the <see cref="LeanTokens"/>. Local structured output (llama.cpp's grammar) grows
    /// fast with optional properties, and Ollama refuses a grammar that is too large; the safe fixes and the checks still
    /// apply to whatever the model writes. Measured on Ollama 0.9: with every setting on the page's sections too, the
    /// largest starter kind is near the size Ollama refuses.
    /// </summary>
    public const int FullDepth = 2;

    /// <summary>The style tokens a deep (lean) node may set.</summary>
    public static IReadOnlyList<string> LeanTokens { get; } = ["size", "tone"];
    public const int MaxNested = 12;
    public const int MaxReasons = 4;
    public const int ReasonMaxLength = 200;
    public const int NameMaxLength = 40;
    public const int TitleMaxLength = 60;

    public static JsonObject For(KindShape kind) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["name"] = new JsonObject { ["type"] = "string", ["maxLength"] = NameMaxLength, ["description"] = "A short name of the arrangement in English, e.g. photo-first." },
            ["title"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["en"] = new JsonObject { ["type"] = "string", ["maxLength"] = TitleMaxLength },
                    ["ar"] = new JsonObject { ["type"] = "string", ["maxLength"] = TitleMaxLength }
                },
                ["required"] = new JsonArray("en", "ar"),
                ["additionalProperties"] = false
            },
            ["reasons"] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = MaxReasons,
                ["items"] = new JsonObject { ["type"] = "string", ["maxLength"] = ReasonMaxLength }
            },
            ["tree"] = Node(kind, 1)
        },
        ["required"] = new JsonArray("name", "title", "reasons", "tree"),
        ["additionalProperties"] = false
    };

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);

    private static JsonObject Node(KindShape kind, int depth)
    {
        var leaf = depth >= SchemaDepth;
        var full = depth < FullDepth;
        var kinds = leaf ? DisplayModel.Kinds.Where(k => !DisplayModel.Nesting.Contains(k)) : DisplayModel.Kinds;
        if (kind.Children.Count == 0) kinds = kinds.Where(k => k != DisplayModel.Children);
        var properties = new JsonObject
        {
            ["kind"] = new JsonObject { ["type"] = "string", ["enum"] = Strings(kinds) },
            ["id"] = new JsonObject { ["type"] = "string", ["maxLength"] = 40 }
        };
        if (kind.Shown.Count > 0)
        {
            properties["property"] = new JsonObject { ["type"] = "string", ["enum"] = Strings(kind.Shown.Select(p => p.Key)) };
            var shownAs = kind.Shown.SelectMany(p => DisplayModel.AsFor.GetValueOrDefault(p.Kind) ?? []).Distinct().ToList();
            if (shownAs.Count > 0) properties["as"] = new JsonObject { ["type"] = "string", ["enum"] = Strings(shownAs) };
            properties["if"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["has-value"] = new JsonObject { ["type"] = "string", ["enum"] = Strings(kind.Shown.Select(p => p.Key)) } },
                ["required"] = new JsonArray("has-value"),
                ["additionalProperties"] = false
            };
        }
        var tokens = new JsonObject();
        foreach (var (name, values) in DisplayModel.Tokens.Where(t => full || LeanTokens.Contains(t.Key)))
            tokens[name] = new JsonObject { ["type"] = "string", ["enum"] = Strings(values) };
        properties["tokens"] = new JsonObject { ["type"] = "object", ["properties"] = tokens, ["additionalProperties"] = false };
        if (full) properties["options"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["aspect"] = new JsonObject { ["type"] = "string", ["enum"] = Strings(DisplayModel.AspectOptions) },
                ["format"] = new JsonObject { ["type"] = "string", ["enum"] = Strings(DisplayModel.DateFormats) }
            },
            ["additionalProperties"] = false
        };
        if (full) properties["text"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["en"] = new JsonObject { ["type"] = "string", ["maxLength"] = 80 },
                ["ar"] = new JsonObject { ["type"] = "string", ["maxLength"] = 80 }
            },
            ["additionalProperties"] = false
        };
        if (kind.Children.Count > 0)
        {
            var childKeys = Strings(kind.Children.Select(c => c.FieldKey));
            if (full) properties["first"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["enum"] = childKeys.DeepClone() } };
            if (full) properties["except"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["enum"] = childKeys.DeepClone() } };
            properties["default"] = new JsonObject { ["type"] = "string", ["maxLength"] = 40 };
        }
        if (!leaf)
            // No maxItems: llama.cpp expands a bounded repetition into one copy of the item per place, which multiplies the
            // grammar at every level (Ollama then fails to load it). DisplayTreeCheck counts the nodes instead.
            properties["children"] = new JsonObject { ["type"] = "array", ["items"] = Node(kind, depth + 1) };

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray("kind"),
            ["additionalProperties"] = false
        };
    }
}

/// <summary>One finding of the format check, at a JSON Pointer into the trees (<c>/trees/default/children/0/as</c>).</summary>
public sealed record TreeIssue(string Path, string Message, bool Warning = false)
{
    public override string ToString() => $"{Path}: {Message}";
}

/// <summary>
/// The checks of a format's trees against its post kind, as DynamicFields makes them when a display draft is saved
/// (kinds, ids, tokens, <c>as</c> per property kind, children allowed by the child rules, conditions, limits), and
/// <b>stricter</b> in one way: the SEO roles (title, lead image, byline, date) are errors in every tree, as when
/// DynamicFields publishes a page display; a draft would only warn. Also the safe fixes made to the model's answer
/// before it is checked (<see cref="Normalize"/>), and the roles added when a repaired answer still leaves one out
/// (<see cref="AddMissingRoles"/>).
/// </summary>
public static class DisplayTreeCheck
{
    /// <summary>Every issue in <paramref name="trees"/> (<c>{ "default": node, "mobile": node, ... }</c>).</summary>
    public static IReadOnlyList<TreeIssue> Check(KindShape kind, string displayKey, JsonObject trees)
    {
        var issues = new List<TreeIssue>();
        if (trees["default"] is not JsonObject)
        {
            issues.Add(new("/trees/default", "A display needs its Default tree."));
            return issues;
        }
        var children = kind.Children.Select(c => c.FieldKey).ToHashSet(StringComparer.Ordinal);
        foreach (var (device, node) in trees)
        {
            var path = $"/trees/{device}";
            if (device is not ("default" or "mobile" or "tablet" or "desktop" or "amp"))
            {
                issues.Add(new(path, $"'{device}' is not a device: default, mobile, tablet, desktop or amp."));
                continue;
            }
            if (node is not JsonObject root)
            {
                issues.Add(new(path, "A tree is one node."));
                continue;
            }
            var count = 0;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            CheckNode(kind, children, root, path, 1, ref count, ids, issues);
            if (count > DisplayModel.MaxNodes) issues.Add(new(path, $"A tree has at most {DisplayModel.MaxNodes} nodes."));

            if (DisplayModel.IsPageKey(displayKey))
                foreach (var (role, carriers) in DisplayModel.RolesOf(kind))
                    if (!Shows(root, carriers))
                        issues.Add(new(path,
                            $"A page ({displayKey}) display shows the {role.Name} ({string.Join(" or ", carriers)}) in every tree; the {device} tree leaves it out."));
        }
        return issues;
    }

    /// <summary>Whether the tree has a value node bound to one of <paramref name="properties"/>.</summary>
    public static bool Shows(JsonObject node, IReadOnlySet<string> properties) =>
        (Str(node, "kind") == DisplayModel.Value && Str(node, "property") is { } p && properties.Contains(p))
        || Nested(node).Any(n => Shows(n, properties));

    /// <summary>Nodes in a tree.</summary>
    public static int Count(JsonObject node) => 1 + Nested(node).Sum(Count);

    /// <summary>Nodes in every tree of <paramref name="trees"/>.</summary>
    public static int CountAll(JsonObject trees) => trees.Select(t => t.Value as JsonObject).OfType<JsonObject>().Sum(Count);

    private static void CheckNode(KindShape kind, HashSet<string> children, JsonObject node, string path, int depth, ref int count,
        HashSet<string> ids, List<TreeIssue> issues)
    {
        count++;
        if (depth > DisplayModel.MaxDepth) issues.Add(new(path, $"A tree nests at most {DisplayModel.MaxDepth} levels."));
        var nodeKind = Str(node, "kind") ?? "";
        if (!DisplayModel.Kinds.Contains(nodeKind))
            issues.Add(new($"{path}/kind", $"'{nodeKind}' is not a node kind; use one of: {string.Join(", ", DisplayModel.Kinds)}."));

        if (Str(node, "id") is { } id)
        {
            if (!DisplayModel.IsId(id)) issues.Add(new($"{path}/id", $"A node id is letters, digits, '_' and '-': '{id}'."));
            else if (!ids.Add(id)) issues.Add(new($"{path}/id", $"The node id '{id}' appears twice in this tree."));
        }

        if (node["tokens"] is JsonObject tokens)
            foreach (var (name, value) in tokens)
            {
                if (!DisplayModel.Tokens.TryGetValue(name, out var allowed))
                    issues.Add(new($"{path}/tokens/{name}", $"'{name}' is not a style token; use one of: {string.Join(", ", DisplayModel.Tokens.Keys)}."));
                else if (value is JsonValue v && v.TryGetValue<string>(out var s))
                {
                    if (!allowed.Contains(s)) issues.Add(new($"{path}/tokens/{name}", $"Token '{name}' is one of: {string.Join(", ", allowed)}; not '{s}'."));
                }
                else if (value is JsonObject perBreakpoint)
                {
                    foreach (var (at, bv) in perBreakpoint)
                        if (!DisplayModel.Breakpoints.Contains(at) || bv is not JsonValue b || !b.TryGetValue<string>(out var bs) || !allowed.Contains(bs))
                            issues.Add(new($"{path}/tokens/{name}/{at}", $"Token '{name}' per breakpoint ({string.Join(", ", DisplayModel.Breakpoints)}) is one of: {string.Join(", ", allowed)}."));
                }
                else issues.Add(new($"{path}/tokens/{name}", $"Token '{name}' is a value, or a value per breakpoint."));
            }
        else if (node["tokens"] is not null) issues.Add(new($"{path}/tokens", "A node's tokens are an object."));

        if (node["options"] is not null and not JsonObject) issues.Add(new($"{path}/options", "A node's options are an object."));

        var nested = node["children"] as JsonArray;
        if (node["children"] is not null && nested is null) issues.Add(new($"{path}/children", "A node's nested nodes are a list."));
        var nestedCount = nested?.Count ?? 0;
        if (!DisplayModel.Nesting.Contains(nodeKind) && nestedCount > 0)
            issues.Add(new($"{path}/children", nodeKind == DisplayModel.Children
                ? "A children node shows the content's children; filter them with only, except, first and displays, not nested nodes."
                : $"A {nodeKind} node holds no nested nodes."));
        if (nodeKind == DisplayModel.Media && nestedCount != 2)
            issues.Add(new($"{path}/children", "A media node holds two nodes: the media and the text beside it."));

        var property = Str(node, "property");
        var shownAs = Str(node, "as");
        if (nodeKind == DisplayModel.Value)
        {
            if (property is null) issues.Add(new($"{path}/property", "A value node names the property it shows."));
            if (shownAs is null) issues.Add(new($"{path}/as", "A value node says what to show the value as."));
            if (property is not null)
            {
                if (kind.Property(property) is not { } p) issues.Add(new($"{path}/property", $"'{property}' is not a value of field '{kind.Key}'."));
                else if (shownAs is not null && DisplayModel.AsFor.GetValueOrDefault(p.Kind) is { } allowed && !allowed.Contains(shownAs))
                    issues.Add(new($"{path}/as", $"'{property}' is {p.Kind}: show it as {string.Join(", ", allowed)}; not '{shownAs}'."));
            }
        }
        else
        {
            if (property is not null && nodeKind != DisplayModel.Link) issues.Add(new($"{path}/property", $"A {nodeKind} node binds no property."));
            if (nodeKind == DisplayModel.Link && property is not null && kind.Property(property) is { } lp && !string.Equals(lp.Kind, "Url", StringComparison.OrdinalIgnoreCase))
                issues.Add(new($"{path}/property", $"A link node links to a Url value; '{property}' is {lp.Kind}."));
            if (shownAs is not null) issues.Add(new($"{path}/as", "Only a value node has 'as'."));
        }

        if (nodeKind == DisplayModel.Text)
        {
            if (node["text"] is not JsonObject words || words.Count == 0 || words.Any(w => w.Value is not JsonValue tv || !tv.TryGetValue<string>(out var t) || string.IsNullOrWhiteSpace(t) || t.Length > DisplayModel.TextMaxLength))
                issues.Add(new($"{path}/text", "A text node needs its words, per language (at most 500 characters each)."));
        }
        else if (node["text"] is not null) issues.Add(new($"{path}/text", "Only a text node has words of its own."));

        if (nodeKind == DisplayModel.Children)
        {
            if (children.Count == 0) issues.Add(new(path, $"Field '{kind.Key}' has no children to show; it allows no child fields."));
            var only = Strings(node["only"]);
            var except = Strings(node["except"]);
            if (only is not null && except is not null) issues.Add(new($"{path}/except", "A children node keeps some fields (only) or leaves some out (except), not both."));
            foreach (var (list, name) in new[] { (only, "only"), (except, "except"), (Strings(node["first"]), "first") })
                for (var i = 0; i < (list?.Count ?? 0); i++)
                    if (!children.Contains(list![i])) issues.Add(new($"{path}/{name}/{i}", $"Field '{kind.Key}' does not allow '{list[i]}' as a child."));
            if (node["displays"] is JsonObject displays)
                foreach (var (child, display) in displays)
                {
                    if (!children.Contains(child)) issues.Add(new($"{path}/displays/{child}", $"Field '{kind.Key}' does not allow '{child}' as a child."));
                    if (display is not JsonValue dv || !dv.TryGetValue<string>(out var dk) || !DisplayModel.IsKey(dk))
                        issues.Add(new($"{path}/displays/{child}", "A display key is lowercase words joined by '-' (e.g. card)."));
                }
            if (Str(node, "default") is { } fallback && !DisplayModel.IsKey(fallback))
                issues.Add(new($"{path}/default", $"'{fallback}' is not a display key (e.g. card)."));
            if (node["limit"] is JsonValue lv && (!lv.TryGetValue<int>(out var limit) || limit < 1 || limit > DisplayModel.MaxChildrenLimit))
                issues.Add(new($"{path}/limit", $"A children node shows 1 to {DisplayModel.MaxChildrenLimit} children."));
        }
        else if (node["only"] is not null || node["except"] is not null || node["first"] is not null || node["displays"] is not null
                 || node["default"] is not null || node["limit"] is not null)
            issues.Add(new(path, "Only a children node has only, except, first, displays, default and limit."));

        if (node["if"] is { } condition) CheckCondition(kind, condition, $"{path}/if", 1, issues);

        for (var i = 0; i < nestedCount; i++)
        {
            if (nested![i] is JsonObject child) CheckNode(kind, children, child, $"{path}/children/{i}", depth + 1, ref count, ids, issues);
            else issues.Add(new($"{path}/children/{i}", "A node is missing."));
        }
    }

    private static void CheckCondition(KindShape kind, JsonNode condition, string path, int depth, List<TreeIssue> issues)
    {
        if (depth > DisplayModel.MaxConditionDepth) { issues.Add(new(path, $"A condition nests at most {DisplayModel.MaxConditionDepth} levels.")); return; }
        if (condition is not JsonObject c || c.Count != 1)
        {
            issues.Add(new(path, "A condition is exactly one of: has-value, equals, not, all, any."));
            return;
        }
        var (name, value) = c.First();
        switch (name)
        {
            case "has-value":
                if (value is not JsonValue hv || !hv.TryGetValue<string>(out var has) || kind.Property(has) is null)
                    issues.Add(new($"{path}/has-value", $"has-value names a value of field '{kind.Key}'."));
                break;
            case "equals":
                if (value is not JsonObject eq || eq.Count != 1) issues.Add(new($"{path}/equals", "equals compares one property: { \"property\": value }."));
                else if (kind.Property(eq.First().Key) is null) issues.Add(new($"{path}/equals/{eq.First().Key}", $"'{eq.First().Key}' is not a value of field '{kind.Key}'."));
                break;
            case "not":
                if (value is null) issues.Add(new($"{path}/not", "not holds a condition."));
                else CheckCondition(kind, value, $"{path}/not", depth + 1, issues);
                break;
            case "all" or "any":
                if (value is not JsonArray list || list.Count == 0) issues.Add(new($"{path}/{name}", $"{name} lists at least one condition."));
                else for (var i = 0; i < list.Count; i++)
                        if (list[i] is { } part) CheckCondition(kind, part, $"{path}/{name}/{i}", depth + 1, issues);
                break;
            default:
                issues.Add(new(path, "A condition is exactly one of: has-value, equals, not, all, any."));
                break;
        }
    }

    // ---- Safe fixes ----

    /// <summary>
    /// The model's tree with the safe fixes made, and what was fixed: nodes of an unknown kind become a stack (when they
    /// nest) or a value (when they bind a property), else are dropped; values of a property the kind does not have, empty
    /// layout nodes and text nodes without words are dropped; an <c>as</c> that does not fit the property becomes the
    /// property's plain choice (the title's: heading); unknown tokens and token values, conditions on unknown values,
    /// what a kind does not hold, and children the kind does not allow are removed; a media node without exactly two
    /// nodes becomes a stack; ids are made valid and unique. The SEO roles are not touched here: a tree that leaves one
    /// out goes back to the model.
    /// </summary>
    public static (JsonObject Tree, IReadOnlyList<string> Fixes) Normalize(KindShape kind, JsonObject tree)
    {
        var fixes = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var next = 0;
        var title = DisplayModel.RolesOf(kind).FirstOrDefault(r => r.Role.Name == "title").Carriers;
        var allowedChildren = kind.Children.Select(c => c.FieldKey).ToHashSet(StringComparer.Ordinal);
        var count = 0;

        JsonObject? Fix(JsonObject source, int depth)
        {
            if (depth > DisplayModel.MaxDepth || count >= DisplayModel.MaxNodes) { fixes.Add("cut a tree that was too deep or too large"); return null; }
            var node = new JsonObject();
            var nodeKind = Str(source, "kind") ?? "";
            var property = Str(source, "property");
            var nestedSource = (source["children"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            if (!DisplayModel.Kinds.Contains(nodeKind))
            {
                if (property is not null && kind.Property(property) is not null) nodeKind = DisplayModel.Value;
                else if (nestedSource.Count > 0) nodeKind = DisplayModel.Stack;
                else { fixes.Add($"dropped a node of unknown kind '{nodeKind}'"); return null; }
                fixes.Add($"made a node of unknown kind a {nodeKind}");
            }
            if (nodeKind == DisplayModel.Children && allowedChildren.Count == 0) { fixes.Add("dropped a children node (the kind has no children)"); return null; }

            node["kind"] = nodeKind;
            count++;

            if (nodeKind == DisplayModel.Value)
            {
                if (property is null || kind.Property(property) is not { } p) { fixes.Add($"dropped a value of unknown property '{property}'"); count--; return null; }
                node["property"] = property;
                var allowed = DisplayModel.AsFor.GetValueOrDefault(p.Kind) ?? ["text"];
                var shownAs = Str(source, "as");
                if (title?.Contains(property) == true && allowed.Contains("heading") && shownAs != "heading")
                {
                    if (shownAs is not null) fixes.Add($"showed the title '{property}' as a heading");
                    shownAs = "heading";
                }
                else if (shownAs is null || !allowed.Contains(shownAs))
                {
                    fixes.Add($"showed '{property}' as {allowed[0]} (not '{shownAs}')");
                    shownAs = allowed[0];
                }
                node["as"] = shownAs;
            }
            else if (nodeKind == DisplayModel.Link && property is not null && kind.Property(property) is { } lp
                     && string.Equals(lp.Kind, "Url", StringComparison.OrdinalIgnoreCase))
                node["property"] = property;

            if (source["tokens"] is JsonObject tokens)
            {
                var kept = new JsonObject();
                foreach (var (name, value) in tokens)
                    if (DisplayModel.Tokens.TryGetValue(name, out var allowed) && value is JsonValue v && v.TryGetValue<string>(out var s) && allowed.Contains(s))
                        kept[name] = s;
                    else if (DisplayModel.Tokens.TryGetValue(name, out var allowed2) && value is JsonValue v2 && v2.TryGetValue<string>(out var s2)
                             && allowed2.Contains(s2.Replace(':', '-')))
                        kept[name] = s2.Replace(':', '-');
                    else fixes.Add($"removed token {name}");
                if (kept.Count > 0) node["tokens"] = kept;
            }

            if (nodeKind == DisplayModel.Value && source["options"] is JsonObject options)
            {
                var kept = new JsonObject();
                foreach (var (name, value) in options)
                    if (value is JsonValue && name is "aspect" or "format" or "lines" or "max" or "sizes") kept[name] = value.DeepClone();
                if (kept.Count > 0) node["options"] = kept;
            }

            if (source["if"] is { } condition)
            {
                if (ConditionOk(kind, condition, 1)) node["if"] = condition.DeepClone();
                else fixes.Add("removed a condition on an unknown value");
            }

            if (nodeKind == DisplayModel.Text)
            {
                var words = new JsonObject();
                if (source["text"] is JsonObject t)
                    foreach (var (lang, value) in t)
                        if (value is JsonValue tv && tv.TryGetValue<string>(out var s) && s.Trim() is { Length: > 0 } trimmed
                            && System.Text.RegularExpressions.Regex.IsMatch(lang, "^[a-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$"))
                            words[lang] = trimmed.Length > DisplayModel.TextMaxLength ? trimmed[..DisplayModel.TextMaxLength] : trimmed;
                if (words.Count == 0) { fixes.Add("dropped a text node without words"); count--; return null; }
                node["text"] = words;
            }

            if (nodeKind == DisplayModel.Children)
            {
                List<string>? Keep(string name)
                {
                    if (Strings(source[name]) is not { } list) return null;
                    var kept = list.Where(allowedChildren.Contains).Distinct(StringComparer.Ordinal).ToList();
                    if (kept.Count != list.Count) fixes.Add($"removed child fields the kind does not allow from {name}");
                    return kept.Count == 0 ? null : kept;
                }
                var only = Keep("only");
                var except = only is null ? Keep("except") : null;
                var first = Keep("first")?.Where(f => (only is null || only.Contains(f)) && except?.Contains(f) != true).ToList();
                if (only is not null) node["only"] = new JsonArray([.. only.Select(k => (JsonNode)k)]);
                if (except is not null) node["except"] = new JsonArray([.. except.Select(k => (JsonNode)k)]);
                if (first is { Count: > 0 }) node["first"] = new JsonArray([.. first.Select(k => (JsonNode)k)]);
                if (source["displays"] is JsonObject displays)
                {
                    var kept = new JsonObject();
                    foreach (var (child, display) in displays)
                        if (allowedChildren.Contains(child) && display is JsonValue dv && dv.TryGetValue<string>(out var dk) && DisplayModel.IsKey(dk))
                            kept[child] = dk;
                    if (kept.Count > 0) node["displays"] = kept;
                }
                if (Str(source, "default") is { } fallback && DisplayModel.IsKey(fallback)) node["default"] = fallback;
                if (source["limit"] is JsonValue lv && lv.TryGetValue<int>(out var limit) && limit is >= 1 and <= DisplayModel.MaxChildrenLimit) node["limit"] = limit;
            }

            if (DisplayModel.Nesting.Contains(nodeKind))
            {
                var nested = new JsonArray();
                foreach (var child in nestedSource)
                    if (Fix(child, depth + 1) is { } fixedChild) nested.Add(fixedChild);
                if (nodeKind == DisplayModel.Media && nested.Count != 2)
                {
                    node["kind"] = DisplayModel.Stack;
                    fixes.Add("made a media node without exactly two parts a stack");
                }
                if (nested.Count == 0) { fixes.Add($"dropped an empty {nodeKind}"); count--; return null; }
                node["children"] = nested;
            }
            else if (nestedSource.Count > 0) fixes.Add($"removed nested nodes from a {nodeKind} node");

            var id = Str(source, "id");
            if (!DisplayModel.IsId(id) || !ids.Add(id!))
            {
                do id = $"n{++next}"; while (!ids.Add(id));
            }
            // id first, as DynamicFields writes it.
            var ordered = new JsonObject { ["id"] = id };
            foreach (var (name, value) in node.ToList())
            {
                node.Remove(name);
                ordered[name] = value;
            }
            return ordered;
        }

        var fixedTree = Fix(tree, 1) ?? new JsonObject { ["id"] = "page", ["kind"] = DisplayModel.Stack, ["children"] = new JsonArray() };
        // A root that is not a layout node is wrapped, so the roles can be added next to it.
        if (!DisplayModel.Nesting.Contains(Str(fixedTree, "kind") ?? "") || Str(fixedTree, "kind") == DisplayModel.Media)
            fixedTree = new JsonObject { ["id"] = UniqueId("page", ids), ["kind"] = DisplayModel.Stack, ["children"] = new JsonArray(fixedTree) };
        return (fixedTree, fixes.Distinct().ToList());
    }

    /// <summary>
    /// The tree with a value node added at the top for each SEO role it leaves out (title as a heading first, then the
    /// lead image, the byline and the date), and the roles added. The last resort after the repair round.
    /// </summary>
    public static (JsonObject Tree, IReadOnlyList<string> Added) AddMissingRoles(KindShape kind, JsonObject tree)
    {
        var added = new List<string>();
        var copy = (JsonObject)tree.DeepClone();
        if (copy["children"] is not JsonArray nested)
        {
            copy = new JsonObject { ["id"] = "page", ["kind"] = DisplayModel.Stack, ["children"] = new JsonArray(copy) };
            nested = (JsonArray)copy["children"]!;
        }
        var ids = new HashSet<string>(Ids(copy), StringComparer.Ordinal);
        // After the node that shows the title, when the page has one at its top; else at the top.
        var titleCarriers = DisplayModel.RolesOf(kind).FirstOrDefault(r => r.Role.Name == "title").Carriers;
        var insert = titleCarriers is null ? 0 : nested.TakeWhile(n => n is not JsonObject o || !Shows(o, titleCarriers)).Count() is var at && at < nested.Count ? at + 1 : 0;
        foreach (var (role, carriers) in DisplayModel.RolesOf(kind))
        {
            if (Shows(copy, carriers)) continue;
            var key = kind.Properties.First(p => carriers.Contains(p.Key)).Key;
            var p = kind.Property(key)!;
            var allowed = DisplayModel.AsFor.GetValueOrDefault(p.Kind) ?? ["text"];
            var shownAs = role.Name == "title" && allowed.Contains("heading") ? "heading" : allowed[0];
            var node = new JsonObject { ["id"] = UniqueId(role.Name.Replace(' ', '-'), ids), ["kind"] = DisplayModel.Value, ["property"] = key, ["as"] = shownAs };
            if (role.Name == "date") node["options"] = new JsonObject { ["format"] = "long" };
            nested.Insert(Math.Min(insert++, nested.Count), node);
            added.Add(role.Name);
        }
        return (copy, added);
    }

    /// <summary>Whether the tree shows the post's body (has a children node).</summary>
    public static bool ShowsBody(JsonObject node) =>
        Str(node, "kind") == DisplayModel.Children || Nested(node).Any(ShowsBody);

    /// <summary>
    /// The tree with a children node (the post's body) added at the end of the page when it has none and the kind has
    /// child fields; and whether one was added. The last resort after the repair round, like <see cref="AddMissingRoles"/>.
    /// </summary>
    public static (JsonObject Tree, bool Added) AddBody(KindShape kind, JsonObject tree)
    {
        if (kind.Children.Count == 0 || ShowsBody(tree)) return (tree, false);
        var copy = (JsonObject)tree.DeepClone();
        if (copy["children"] is not JsonArray nested || !DisplayModel.Nesting.Contains(Str(copy, "kind") ?? ""))
        {
            copy = new JsonObject { ["id"] = "page", ["kind"] = DisplayModel.Stack, ["children"] = new JsonArray(copy) };
            nested = (JsonArray)copy["children"]!;
        }
        nested.Add(new JsonObject { ["id"] = UniqueId("body", new HashSet<string>(Ids(copy), StringComparer.Ordinal)), ["kind"] = DisplayModel.Children });
        return (copy, true);
    }

    private static IEnumerable<string> Ids(JsonObject node)
    {
        if (Str(node, "id") is { } id) yield return id;
        foreach (var child in Nested(node))
            foreach (var nested in Ids(child)) yield return nested;
    }

    private static string UniqueId(string start, HashSet<string> ids)
    {
        var id = start;
        for (var n = 2; !ids.Add(id); n++) id = $"{start}-{n}";
        return id;
    }

    private static bool ConditionOk(KindShape kind, JsonNode condition, int depth)
    {
        if (depth > DisplayModel.MaxConditionDepth || condition is not JsonObject c || c.Count != 1) return false;
        var (name, value) = c.First();
        return name switch
        {
            "has-value" => value is JsonValue v && v.TryGetValue<string>(out var p) && kind.Property(p) is not null,
            "equals" => value is JsonObject eq && eq.Count == 1 && kind.Property(eq.First().Key) is not null,
            "not" => value is not null && ConditionOk(kind, value, depth + 1),
            "all" or "any" => value is JsonArray list && list.Count > 0 && list.All(x => x is not null && ConditionOk(kind, x, depth + 1)),
            _ => false
        };
    }

    /// <summary>
    /// How many nodes differ between two trees, compared by id: added, removed, or changed (kind, property, as, tokens,
    /// options, condition, children settings, place). 0: the same tree.
    /// </summary>
    public static int Changed(JsonObject proposed, JsonObject saved)
    {
        Dictionary<string, string> Flatten(JsonObject trees)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (device, tree) in trees)
                if (tree is JsonObject root) Walk(root, device, "", map);
            return map;
        }

        static void Walk(JsonObject node, string device, string parent, Dictionary<string, string> map)
        {
            var copy = (JsonObject)node.DeepClone();
            copy.Remove("children");
            var id = Str(node, "id") ?? Guid.NewGuid().ToString("N");
            map[$"{device}/{id}"] = parent + "|" + copy.ToJsonString();
            var i = 0;
            foreach (var child in Nested(node)) Walk(child, device, $"{id}#{i++}", map);
        }

        var a = Flatten(proposed);
        var b = Flatten(saved);
        return a.Keys.Union(b.Keys).Count(k => !a.TryGetValue(k, out var x) || !b.TryGetValue(k, out var y) || x != y);
    }

    internal static IEnumerable<JsonObject> Nested(JsonObject node) => (node["children"] as JsonArray)?.OfType<JsonObject>() ?? [];

    internal static string? Str(JsonObject node, string name) =>
        node[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static List<string>? Strings(JsonNode? node) =>
        node is JsonArray list ? [.. list.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "")] : null;

    /// <summary>Issues as DynamicFields-style field issues (for the patch and the repair message).</summary>
    public static IReadOnlyList<FieldIssue> AsFieldIssues(IEnumerable<TreeIssue> issues) =>
        [.. issues.Where(i => !i.Warning).Select(i => new FieldIssue(i.Path, i.Message))];

    internal static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);
}
