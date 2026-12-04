using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Formats;

/// <summary>
/// The messages of a format job. The instructions are in English (models follow them best); the reasons are written in
/// the post's language and the title in English and Arabic. The model gets the kind's values and children, the SEO roles
/// it must show, the formats the tenant has (to make a different one), the post's features (numbers only: no text of
/// the post is sent) and the examples, best first.
/// </summary>
public static class FormatPrompt
{
    public static IReadOnlyList<ChatMessage> Build(FormatContext context, IReadOnlyList<FormatExample> examples, IReadOnlyList<string> existingKeys,
        string? name)
    {
        var kind = context.Kind;
        var language = context.Culture.StartsWith("ar", StringComparison.OrdinalIgnoreCase) ? "Modern Standard Arabic" : "English";
        var roles = DisplayModel.RolesOf(kind);
        var titleKey = roles.FirstOrDefault(r => r.Role.Name == "title").Carriers?.FirstOrDefault();

        var system = $$"""
            You design the page layout of news posts. A layout is a "display tree" of nodes; it arranges the post's values
            and never changes them. You write one new page format for one post kind.
            Node kinds:
            - stack (children one under another), row (side by side), grid (columns; token "columns"), media (exactly two
              children: the media and the text beside it), link (wraps its children), divider (a line);
            - value: shows one "property" of the post "as" something that fits the property's kind (listed below);
            - children: shows the post's body (its child contents) in order; "first" lists child fields to put first,
              "except" leaves some out; never nest nodes inside a children node;
            - text: static words, { "en": ..., "ar": ... }.
            Any node may have "tokens" (style: width, align, spacing, tone, size, aspect, columns, layout) and
            "if": { "has-value": property } to show it only when the value is there.
            Rules:
            - The page must show, in the tree: {{string.Join("; ", roles.Select(r => $"the {r.Role.Name} ({string.Join(" or ", r.Carriers)})"))}}.
              {{(titleKey is null ? "" : $"Show the title '{titleKey}' as a heading, once.")}}
            - Keep the reading order of the body: show it with one children node.
            - Use only the property keys and child fields listed below. Do not invent keys.
            - Make the arrangement fit the post's features and the reading situation, and make it different from the formats
              the tenant already has.
            - Give a short English name (lowercase words joined by '-'), a title in English and in Arabic, and up to four
              short reasons written in {{language}}.
            - Answer with one JSON object that matches the schema, and nothing else.
            """;

        var user = new StringBuilder();
        user.AppendLine($"Post kind: {kind.Key} (\"{kind.Title}\", schema.org {kind.SchemaType}).");
        user.AppendLine("Its values (key: kind, schema.org property; show it as):");
        foreach (var p in kind.Shown)
            user.AppendLine($"- {p.Key}: {p.Kind}{(p.SchemaProperty is null ? "" : $", {p.SchemaProperty}")}; as {string.Join(" | ", DisplayModel.AsFor.GetValueOrDefault(p.Kind) ?? ["text"])}");
        user.AppendLine(kind.Children.Count == 0
            ? "It has no child contents (no children node)."
            : $"Its child fields (for a children node's first/except): {string.Join(", ", kind.Children.Select(c => c.FieldKey))}.");
        user.AppendLine(existingKeys.Count == 0
            ? "The tenant has no page formats of this kind yet."
            : $"The tenant's page formats of this kind: {string.Join(", ", existingKeys)}.");

        if (context.Features is { } f)
            user.AppendLine($"The post: {f.Words} words ({f.Length}), {f.Images} images, {f.Galleries} galleries, {f.Videos} videos, {f.Audio} audio, {f.Quotes} quotes, {f.Sections} sections{(f.CategoryId is null ? "" : $", category {f.CategoryId}")}.");
        if (context.Device is { } device) user.AppendLine($"Most readers of this format read on: {device}.");
        if (!string.IsNullOrWhiteSpace(name)) user.AppendLine($"The editor named the format: {SeoPrompt.Clean(name)}.");

        if (examples.Count > 0)
        {
            user.AppendLine();
            user.AppendLine("Examples: page formats of this kind the tenant uses, best first (learn the style; do not copy one):");
            foreach (var e in examples)
                user.AppendLine($"{e.Key} ({e.Source}): {(e.Trees["default"] ?? e.Trees).ToJsonString()}");
        }

        return [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, user.ToString())];
    }

    /// <summary>The follow-up after a tree that failed the checks: the issues, and the same rules.</summary>
    public static ChatMessage Repair(IReadOnlyList<TreeIssue> issues) => new(ChatRole.User,
        "The display tree has these problems:\n" + string.Join("\n", issues.Where(i => !i.Warning).Take(20).Select(i => $"- {i.Path.Replace("/trees/default", "/tree")}: {i.Message}"))
        + "\nAnswer again with one corrected JSON object that matches the schema, and nothing else.");

    /// <summary>The answer as a JSON object (code fences tolerated); null when it is not one.</summary>
    public static JsonObject? Parse(string answer)
    {
        var text = answer.Trim();
        // Reasoning models may think aloud first.
        var think = text.LastIndexOf("</think>", StringComparison.Ordinal);
        if (think >= 0) text = text[(think + 8)..].Trim();
        return SeoCapability.Parse(text, ["name", "title", "reasons", "tree"]) is { } parsed && parsed["tree"] is JsonObject ? parsed : null;
    }
}
