using System.Text.Json;
using System.Text.Json.Nodes;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Formats;

/// <summary>A starter post kind as DynamicFields publishes it (post.news), and trees for it.</summary>
internal static class FormatTestData
{
    public const string SnapshotJson = """
        {
          "key": "post.news", "version": 3, "title": "News", "schemaType": "NewsArticle",
          "properties": [
            { "key": "headline", "label": "Headline", "kind": "Text", "schemaProperty": "headline" },
            { "key": "description", "label": "Summary", "kind": "Text", "schemaProperty": "description", "group": "seo" },
            { "key": "seoTitle", "label": "SEO title", "kind": "Text", "group": "seo" },
            { "key": "image", "label": "Image", "kind": "Asset", "schemaProperty": "image" },
            { "key": "author", "label": "Author", "kind": "Text", "schemaProperty": "author" },
            { "key": "staffAuthors", "label": "Staff", "kind": "User", "multiple": true },
            { "key": "datePublished", "label": "Published", "kind": "DateTime", "schemaProperty": "datePublished" },
            { "key": "dateModified", "label": "Modified", "kind": "DateTime", "schemaProperty": "dateModified" },
            { "key": "section", "label": "Section", "kind": "Term", "schemaProperty": "articleSection" },
            { "key": "keywords", "label": "Keywords", "kind": "Keyword", "multiple": true, "group": "seo" }
          ],
          "children": [ { "fieldKey": "block.body", "schemaProperty": "articleBody" } ]
        }
        """;

    public static KindShape News { get; } = KindShape.FromSnapshot(JsonDocument.Parse(SnapshotJson).RootElement);

    /// <summary>A page that shows every role, the body and a few more values.</summary>
    public static JsonObject ValidTree() => JsonNode.Parse("""
        { "id": "page", "kind": "stack", "tokens": { "spacing": "md" }, "children": [
          { "id": "section", "kind": "value", "property": "section", "as": "chips", "if": { "has-value": "section" } },
          { "id": "title", "kind": "value", "property": "headline", "as": "heading", "tokens": { "size": "xl" } },
          { "id": "meta", "kind": "row", "children": [
            { "id": "byline", "kind": "value", "property": "author", "as": "text" },
            { "id": "published", "kind": "value", "property": "datePublished", "as": "date" }
          ] },
          { "id": "lead", "kind": "value", "property": "image", "as": "image" },
          { "id": "body", "kind": "children", "default": "default" }
        ] }
        """)!.AsObject();

    public static JsonObject Trees(JsonObject tree) => new() { ["default"] = tree.DeepClone() };

    /// <summary>A model answer with <paramref name="tree"/>.</summary>
    public static string Answer(JsonObject tree, string name = "photo first") => new JsonObject
    {
        ["name"] = name,
        ["title"] = new JsonObject { ["en"] = "Photo first", ["ar"] = "الصورة أولاً" },
        ["reasons"] = new JsonArray("الصورة تجذب القارئ", "العنوان تحتها"),
        ["tree"] = tree.DeepClone()
    }.ToJsonString();
}
