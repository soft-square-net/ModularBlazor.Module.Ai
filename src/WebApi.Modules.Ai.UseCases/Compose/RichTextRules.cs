using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Compose;

/// <summary>What the caller may do to a rich text value (Content's <c>richText</c>: <c>none</c>, <c>basic</c>, <c>full</c>).</summary>
public enum RichLevel
{
    /// <summary>Nothing in a rich text value: the assistant does not write one for this caller.</summary>
    None = 0,

    /// <summary><c>content.richtext.basic</c>: words, bold, italic, underline and line breaks.</summary>
    Basic = 1,

    /// <summary><c>content.richtext.full</c>: also links, headings h2-h4, lists and quotes.</summary>
    Full = 2
}

/// <summary>
/// What a written text may hold. A model's HTML is cleaned to the tags the user holds the right to (the plan's rule: the
/// assistant never lets a user write what they could not type). Content cleans and checks the same again on save; this
/// keeps the assistant from proposing what Content would refuse. Only a safe <c>href</c> survives on a link.
/// </summary>
public static partial class RichTextRules
{
    private static readonly HashSet<string> BasicTags = new(StringComparer.Ordinal) { "p", "br", "strong", "b", "em", "i", "u" };
    private static readonly HashSet<string> FullTags = new(StringComparer.Ordinal) { "a", "h2", "h3", "h4", "ul", "ol", "li", "blockquote" };
    private static readonly HashSet<string> DropWithContent = new(StringComparer.Ordinal)
        { "script", "style", "iframe", "object", "embed", "template", "noscript", "svg", "math" };

    public static RichLevel Parse(string? level) => level?.ToLowerInvariant() switch
    {
        "full" => RichLevel.Full,
        "basic" => RichLevel.Basic,
        _ => RichLevel.None
    };

    /// <summary>The tags a caller at <paramref name="level"/> may write, for the prompt.</summary>
    public static string TagList(RichLevel level) => level switch
    {
        RichLevel.Full => "p, br, strong, em, u, a (href), h2, h3, h4, ul, ol, li, blockquote",
        RichLevel.Basic => "p, br, strong, em, u",
        _ => ""
    };

    /// <summary>Whether the value has a link, heading, list or quote: formatting a basic caller must leave as it is.</summary>
    public static bool HasFullFormatting(string? html)
    {
        foreach (Match m in TagPattern().Matches(html ?? ""))
            if (m.Groups[2].Success && FullTags.Contains(m.Groups[2].Value.ToLowerInvariant())) return true;
        return false;
    }

    /// <summary>
    /// The HTML cleaned to <paramref name="level"/>: other tags go (their text stays), scripts and the like go with their
    /// content, comments go, and the only attribute kept is a safe <c>href</c> on a link at the full level.
    /// </summary>
    public static string Clean(string html, RichLevel level)
    {
        if (level == RichLevel.None) return Plain(html);
        var output = new StringBuilder(html.Length);
        var at = 0;
        string? dropping = null;
        foreach (Match m in TagPattern().Matches(html))
        {
            if (dropping is null) output.Append(Text(html.AsSpan(at, m.Index - at)));
            at = m.Index + m.Length;
            if (!m.Groups[2].Success) continue; // a comment, a doctype or a processing instruction
            var name = m.Groups[2].Value.ToLowerInvariant();
            var closing = m.Groups[1].Value == "/";
            if (dropping is not null)
            {
                if (closing && name == dropping) dropping = null;
                continue;
            }
            if (DropWithContent.Contains(name))
            {
                if (!closing && m.Groups[4].Value != "/") dropping = name;
                continue;
            }
            var allowed = BasicTags.Contains(name) || (level == RichLevel.Full && FullTags.Contains(name));
            if (!allowed) continue;
            if (closing)
            {
                if (name != "br") output.Append("</").Append(name).Append('>');
                continue;
            }
            if (name == "a")
            {
                var href = Href(m.Groups[3].Value);
                if (href is null) { output.Append("<a>"); continue; }
                output.Append("<a href=\"").Append(WebUtility.HtmlEncode(href)).Append('"');
                if (href.StartsWith("http", StringComparison.OrdinalIgnoreCase)) output.Append(" rel=\"noopener\"");
                output.Append('>');
                continue;
            }
            output.Append('<').Append(name).Append('>');
        }
        if (dropping is null) output.Append(Text(html.AsSpan(at)));
        return output.ToString().Trim();
    }

    /// <summary>The text of a value with no markup at all: tags removed, entities decoded, paragraphs and breaks kept as new lines.</summary>
    public static string Plain(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var withBreaks = BreakPattern().Replace(html, "\n");
        var dropped = ScriptPattern().Replace(withBreaks, "");
        var text = WebUtility.HtmlDecode(TagPattern().Replace(dropped, ""));
        return string.Join('\n', text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length > 0));
    }

    private static string Text(ReadOnlySpan<char> text) => text.IsEmpty ? "" : text.ToString();

    private static string? Href(string attributes)
    {
        var m = HrefPattern().Match(attributes);
        if (!m.Success) return null;
        var value = WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
        return SafeHref().IsMatch(value) ? value : null;
    }

    [GeneratedRegex("""<!--[\s\S]*?(?:-->|$)|<![^>]*>|<\?[^>]*>|<(/?)([a-zA-Z][a-zA-Z0-9-]*)((?:"[^"]*"|'[^']*'|[^'">])*?)(/?)>""")]
    private static partial Regex TagPattern();

    [GeneratedRegex("""(?<![\w-])href\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))""", RegexOptions.IgnoreCase)]
    private static partial Regex HrefPattern();

    [GeneratedRegex("""^(?:https?://[^\s"<>]+|mailto:[^\s"<>]+|/(?!/)[^\s"<>]*|#[^\s"<>]*)$""", RegexOptions.IgnoreCase)]
    private static partial Regex SafeHref();

    [GeneratedRegex("""<br\s*/?>|</(?:p|h[1-6]|li|blockquote|ul|ol)>""", RegexOptions.IgnoreCase)]
    private static partial Regex BreakPattern();

    [GeneratedRegex("""<(script|style|iframe|object|embed|template|noscript|svg|math)\b[\s\S]*?(?:</\1\s*>|$)""", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptPattern();

    [GeneratedRegex(@"[ \t ]+")]
    private static partial Regex Spaces();
}
