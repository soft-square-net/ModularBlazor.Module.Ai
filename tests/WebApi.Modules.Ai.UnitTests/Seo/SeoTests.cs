using System.Text.Json;
using System.Text.Json.Nodes;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Seo;

public sealed class GroupSchemaTests
{
    private static readonly JsonElement ContentSchema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "headline": { "type": "string", "x-group": "main" },
            "metaTitle": { "type": "string", "title": "Meta title", "maxLength": 60, "x-group": "seo", "x-widget": "text" },
            "metaDescription": { "type": "string", "maxLength": 160, "x-group": "seo" },
            "tags": { "type": "array", "items": { "type": "string", "x-lookup": "keywords" } }
          },
          "required": ["headline"]
        }
        """).RootElement;

    [Fact]
    public void Extract_keeps_only_the_groups_values_all_required_and_nothing_else()
    {
        var (schema, keys) = GroupSchema.Extract(ContentSchema, GroupSchema.SeoGroup)!.Value;

        keys.ShouldBe(["metaTitle", "metaDescription"]);
        schema["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["metaTitle", "metaDescription"]);
        schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["metaTitle", "metaDescription"]);
        schema["additionalProperties"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public void Extract_strips_the_platforms_annotations_but_keeps_titles_and_limits()
    {
        var (schema, _) = GroupSchema.Extract(ContentSchema, GroupSchema.SeoGroup)!.Value;
        var title = schema["properties"]!["metaTitle"]!.AsObject();

        title.ContainsKey("x-group").ShouldBeFalse();
        title.ContainsKey("x-widget").ShouldBeFalse();
        title["title"]!.GetValue<string>().ShouldBe("Meta title");
        title["maxLength"]!.GetValue<int>().ShouldBe(60);
    }

    [Fact]
    public void A_field_without_the_group_gives_nothing()
    {
        GroupSchema.Extract(ContentSchema, "social").ShouldBeNull();
        GroupSchema.Extract(JsonDocument.Parse("{}").RootElement, "seo").ShouldBeNull();
    }

    [Fact]
    public void Merge_changes_only_the_given_keys()
    {
        var content = JsonDocument.Parse("""{ "headline": "H", "metaTitle": "old", "tags": ["a"] }""").RootElement;
        var proposed = new JsonObject { ["metaTitle"] = "new", ["metaDescription"] = "desc", ["headline"] = "hacked" };

        var merged = GroupSchema.Merge(content, proposed, ["metaTitle", "metaDescription"]);

        merged.GetProperty("headline").GetString().ShouldBe("H");
        merged.GetProperty("metaTitle").GetString().ShouldBe("new");
        merged.GetProperty("metaDescription").GetString().ShouldBe("desc");
        merged.GetProperty("tags").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public void Pick_reads_the_current_values()
    {
        var content = JsonDocument.Parse("""{ "headline": "H", "metaTitle": "old" }""").RootElement;
        var picked = GroupSchema.Pick(content, ["metaTitle", "metaDescription"]);
        picked.Select(p => p.Key).ShouldBe(["metaTitle"]);
    }
}

public sealed class SeoAnswerTests
{
    private static readonly string[] Keys = ["metaTitle", "metaDescription"];

    [Fact]
    public void Parse_keeps_the_groups_keys_only()
    {
        var parsed = SeoCapability.Parse("""{ "metaTitle": "T", "metaDescription": "D", "headline": "no" }""", Keys)!;
        parsed.Select(p => p.Key).ShouldBe(["metaTitle", "metaDescription"]);
    }

    [Fact]
    public void Parse_tolerates_code_fences()
    {
        var parsed = SeoCapability.Parse("```json\n{ \"metaTitle\": \"T\" }\n```", Keys)!;
        parsed["metaTitle"]!.GetValue<string>().ShouldBe("T");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("")]
    public void Parse_gives_null_for_anything_but_an_object(string answer)
    {
        SeoCapability.Parse(answer, Keys).ShouldBeNull();
    }

    [Fact]
    public void OnlyAbout_keeps_the_issues_of_the_groups_values()
    {
        FieldIssue[] issues =
        [
            new("/content/metaTitle", "too long"),
            new("/content/metaDescription/0", "nested"),
            new("/content/metaTitleExtra", "a different key"),
            new("/content/headline", "required")
        ];

        SeoCapability.OnlyAbout(issues, Keys).Select(i => i.Message).ShouldBe(["too long", "nested"]);
    }
}
