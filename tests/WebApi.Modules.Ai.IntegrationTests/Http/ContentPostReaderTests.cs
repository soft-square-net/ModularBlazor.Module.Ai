using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Http;

/// <summary>Reading Content's post: its own text and the text of its translations (for "Suggest with AI").</summary>
public sealed class ContentPostReaderTests
{
    private const string Post = """
        {
          "id": 7, "version": 12, "title": "سيول في الإسكندرية", "body": "",
          "document": {
            "schemaId": "post", "schemaVersion": 3,
            "content": { "headline": "سيول في الإسكندرية", "body": "أغرقت الأمطار الغزيرة شوارع الإسكندرية.", "keywords": ["41"] },
            "style": {},
            "children": []
          },
          "translations": [
            { "language": "en", "updatedAt": "2026-12-01T10:00:00Z", "updatedBy": "u1",
              "nodes": { "$root": {
                "headline": { "value": "Floods in Alexandria", "sourceHash": "h1" },
                "tags": { "value": ["rain", "floods"], "sourceHash": "h2" } } } },
            { "language": "fr", "nodes": {} },
            { "nodes": { "$root": { "headline": { "value": "no language", "sourceHash": "h" } } } }
          ]
        }
        """;

    [Fact]
    public void The_post_keeps_its_own_text_and_each_translations_text()
    {
        var post = ContentPostReader.Parse(JsonDocument.Parse(Post).RootElement);

        post.Texts.ShouldContain("أغرقت الأمطار الغزيرة شوارع الإسكندرية.");
        post.Translations.Keys.ShouldBe(["en"]);
        post.Translations["en"].ShouldBe(["Floods in Alexandria", "rain", "floods"]);
    }

    [Fact]
    public void A_post_without_translations_has_none()
    {
        var post = ContentPostReader.Parse(JsonDocument.Parse(Post.Replace("\"translations\"", "\"other\"")).RootElement);
        post.Translations.ShouldBeEmpty();
    }
}
