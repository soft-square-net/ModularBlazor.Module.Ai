namespace soft.square.net.WebApi.Modules.Ai.UseCases.Analysis;

/// <summary>
/// The style tokens a layout suggestion may set: the theme's pinned ones, as the studio's contract names them
/// (<c>{ "property": "width", "token": "wide" }</c>), never a raw value, hex color or CSS. A copy of the subset of the
/// Content Designer's <c>StyleTokens</c> that is about how a part looks (the structural ones, such as the heading level,
/// the grid columns and rows or the page layout, are not suggested). The studio checks the token again and refuses one it
/// does not pin, so a stale copy here can only make a suggestion refused, never write a raw value.
/// </summary>
public static class StyleTokens
{
    private static readonly string[] Colors = ["primary", "secondary", "surface", "text", "muted", "accent", "inverse", "brand-1", "brand-2"];

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Values { get; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["width"] = ["content", "wide", "full", "half", "third"],
        ["align"] = ["start", "center", "end"],
        ["spacing"] = ["none", "sm", "md", "lg", "xl"],
        ["tone"] = ["default", "muted", "accent", "inverse"],
        ["size"] = ["sm", "md", "lg", "xl"],
        ["foreground"] = Colors,
        ["background"] = Colors,
        ["font"] = ["body", "heading", "serif", "sans", "mono"],
        ["fontSize"] = ["xs", "sm", "md", "lg", "xl", "2xl", "3xl", "4xl"]
    };

    public static bool IsPinned(string? property, string? token) =>
        property is not null && token is not null && Values.TryGetValue(property, out var tokens) && tokens.Contains(token, StringComparer.Ordinal);

    /// <summary>The tokens as the model is told them: <c>width: content | wide | ...</c>, one line each.</summary>
    public static string Describe() => string.Join('\n', Values.Select(v => $"- {v.Key}: {string.Join(" | ", v.Value)}"));
}
