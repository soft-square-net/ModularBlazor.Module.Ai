using System.Text.Json;
using System.Text.Json.Nodes;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using static soft.square.net.WebApi.Modules.Ai.UnitTests.Formats.FormatTestData;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Formats;

/// <summary>The module's copy of DynamicFields' display rules, the safe fixes and the answer schema.</summary>
public sealed class DisplayTreeRulesTests
{
    [Fact]
    public void A_snapshot_reads_as_the_kind_and_the_page_shows_neither_seo_only_values_nor_members()
    {
        News.Key.ShouldBe("post.news");
        News.Version.ShouldBe(3);
        News.SchemaType.ShouldBe("NewsArticle");
        News.Children.Single().ShouldBe(new KindChild("block.body", "articleBody"));
        News.Property("keywords")!.Multiple.ShouldBeTrue();

        var shown = News.Shown.Select(p => p.Key).ToList();
        shown.ShouldContain("description"); // seo group, but schema.org's description
        shown.ShouldNotContain("seoTitle");
        shown.ShouldNotContain("keywords");
        shown.ShouldNotContain("staffAuthors");
    }

    [Fact]
    public void A_valid_page_passes()
    {
        DisplayTreeCheck.Check(News, "full-photo-first", Trees(ValidTree())).Where(i => !i.Warning).ShouldBeEmpty();
    }

    [Fact]
    public void A_page_display_must_show_every_seo_role_but_another_display_need_not()
    {
        var tree = ValidTree();
        ((JsonArray)tree["children"]!).RemoveAt(3); // the lead image

        var issues = DisplayTreeCheck.Check(News, "full-visual", Trees(tree));
        issues.Single().Message.ShouldContain("lead image");
        DisplayTreeCheck.Check(News, "card", Trees(tree)).ShouldBeEmpty();
    }

    [Fact]
    public void Every_device_tree_of_a_page_is_checked_for_the_roles()
    {
        var trees = Trees(ValidTree());
        trees["mobile"] = JsonNode.Parse("""{ "id": "m", "kind": "stack", "children": [ { "id": "t", "kind": "value", "property": "headline", "as": "heading" } ] }""");

        var issues = DisplayTreeCheck.Check(News, "full-x", trees);

        issues.Count.ShouldBe(3);
        issues.ShouldAllBe(i => i.Path == "/trees/mobile");
    }

    [Theory]
    [InlineData("""{ "id": "x", "kind": "value", "property": "headline", "as": "image" }""", "/as")]
    [InlineData("""{ "id": "x", "kind": "value", "property": "nope", "as": "text" }""", "/property")]
    [InlineData("""{ "id": "x", "kind": "children", "only": ["block.quote"] }""", "/only/0")]
    [InlineData("""{ "id": "x", "kind": "carousel" }""", "/kind")]
    [InlineData("""{ "id": "x", "kind": "row", "tokens": { "spacing": "huge" } }""", "/tokens/spacing")]
    [InlineData("""{ "id": "x", "kind": "media", "children": [] }""", "/children")]
    [InlineData("""{ "id": "x", "kind": "text" }""", "/text")]
    [InlineData("""{ "id": "x", "kind": "stack", "if": { "has-value": "nope" } }""", "/if/has-value")]
    public void A_node_DynamicFields_would_refuse_is_an_issue(string node, string pathEnd)
    {
        var tree = ValidTree();
        ((JsonArray)tree["children"]!).Add(JsonNode.Parse(node));

        DisplayTreeCheck.Check(News, "full-x", Trees(tree)).ShouldContain(i => i.Path.EndsWith(pathEnd));
    }

    [Fact]
    public void A_display_needs_its_default_tree_and_ids_are_unique()
    {
        DisplayTreeCheck.Check(News, "full-x", new JsonObject { ["mobile"] = ValidTree() }).Single().Path.ShouldBe("/trees/default");

        var tree = ValidTree();
        ((JsonArray)tree["children"]!).Add(JsonNode.Parse("""{ "id": "title", "kind": "divider" }"""));
        DisplayTreeCheck.Check(News, "full-x", Trees(tree)).ShouldContain(i => i.Message.Contains("appears twice"));
    }

    [Fact]
    public void The_safe_fixes_make_a_sloppy_tree_valid_without_adding_roles()
    {
        var sloppy = JsonNode.Parse("""
            { "kind": "stack", "children": [
              { "id": "title", "kind": "value", "property": "headline", "as": "image" },
              { "id": "title", "kind": "value", "property": "datePublished", "as": "date", "tokens": { "spacing": "huge", "glow": "on" } },
              { "kind": "value", "property": "invented", "as": "text" },
              { "id": "side", "kind": "media", "children": [ { "id": "a", "kind": "value", "property": "image", "as": "image" } ] },
              { "id": "empty", "kind": "row", "children": [] },
              { "id": "words", "kind": "text" },
              { "id": "who", "kind": "value", "property": "author", "as": "text" },
              { "id": "body", "kind": "children", "only": ["block.body", "block.quote"] }
            ] }
            """)!.AsObject();

        var (tree, fixes) = DisplayTreeCheck.Normalize(News, sloppy);

        fixes.ShouldNotBeEmpty();
        DisplayTreeCheck.Check(News, "full-x", Trees(tree)).Where(i => !i.Warning).ShouldBeEmpty();
        var json = tree.ToJsonString();
        json.ShouldNotContain("invented");
        json.ShouldNotContain("glow");
        json.ShouldNotContain("block.quote");
        json.ShouldContain("\"as\":\"heading\""); // a title shown as an image becomes the heading
    }

    [Fact]
    public void A_root_that_is_not_a_layout_is_wrapped()
    {
        var (tree, _) = DisplayTreeCheck.Normalize(News, JsonNode.Parse("""{ "id": "t", "kind": "value", "property": "headline", "as": "heading" }""")!.AsObject());

        tree["kind"]!.GetValue<string>().ShouldBe("stack");
        DisplayTreeCheck.Count(tree).ShouldBe(2);
    }

    [Fact]
    public void Missing_roles_are_added_at_the_top_title_first()
    {
        var bare = JsonNode.Parse("""{ "id": "page", "kind": "stack", "children": [ { "id": "body", "kind": "children" } ] }""")!.AsObject();

        var (tree, added) = DisplayTreeCheck.AddMissingRoles(News, bare);

        added.ShouldBe(["title", "lead image", "byline", "date"]);
        var nested = ((JsonArray)tree["children"]!).Select(n => n!["property"]?.GetValue<string>()).ToList();
        nested.ShouldBe(["headline", "image", "author", "datePublished", null]); // no title at the top: all at the top
        tree["children"]![0]!["as"]!.GetValue<string>().ShouldBe("heading");
        DisplayTreeCheck.Check(News, "full-x", Trees(tree)).Where(i => !i.Warning).ShouldBeEmpty();
        DisplayTreeCheck.AddMissingRoles(News, ValidTree()).Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Photo first", "full-photo-first")]
    [InlineData("  full-Visual Story! ", "full-visual-story")]
    [InlineData("2 column layout", "full-column-layout")]
    [InlineData("الصورة أولاً", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_format_name_becomes_a_page_key(string? name, string? key)
    {
        DisplayModel.FormatKey(name).ShouldBe(key);
        if (key is not null) DisplayModel.IsPageKey(key).ShouldBeTrue();
    }

    [Fact]
    public void A_taken_key_gets_a_number()
    {
        DisplayModel.Unique("full-visual", ["full", "card"]).ShouldBe("full-visual");
        DisplayModel.Unique("full-visual", ["full-visual", "full-visual-2"]).ShouldBe("full-visual-3");
        DisplayModel.IsPageKey("full").ShouldBeTrue();
        DisplayModel.IsPageKey("fullness").ShouldBeFalse();
        DisplayModel.IsPageKey("card").ShouldBeFalse();
    }

    [Fact]
    public void Changed_counts_nodes_added_removed_or_changed_by_id()
    {
        var proposed = Trees(ValidTree());
        DisplayTreeCheck.Changed(proposed, Trees(ValidTree())).ShouldBe(0);

        var edited = ValidTree();
        edited["children"]![1]!["tokens"]!["size"] = "lg";              // changed
        ((JsonArray)edited["children"]!).RemoveAt(0);                     // removed (and the others move up)
        ((JsonArray)edited["children"]!).Add(JsonNode.Parse("""{ "id": "rule", "kind": "divider" }""")); // added
        DisplayTreeCheck.Changed(proposed, Trees(edited)).ShouldBeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public void The_answer_schema_offers_the_kinds_values_and_children()
    {
        var schema = DisplayTreeSchema.For(News).ToJsonString();

        schema.ShouldContain("\"headline\"");
        schema.ShouldContain("\"block.body\"");
        schema.ShouldNotContain("\"seoTitle\"");
        schema.ShouldNotContain("\"staffAuthors\"");
        schema.ShouldNotContain("$ref");
        var root = JsonDocument.Parse(schema).RootElement;
        root.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ShouldContain("tree");
    }

    [Fact]
    public void Deep_nodes_get_a_lean_shape_so_a_local_grammar_stays_small()
    {
        var tree = DisplayTreeSchema.For(News)["properties"]!["tree"]!.AsObject();
        JsonObject Props(JsonObject node) => node["properties"]!.AsObject();
        JsonObject Below(JsonObject node) => Props(node)["children"]!["items"]!.AsObject();

        var root = tree;
        var deep = Below(root); // the root is depth 1; FullDepth 2 is its children
        Props(root).ContainsKey("options").ShouldBeTrue();
        Props(root)["tokens"]!["properties"]!.AsObject().Count.ShouldBe(DisplayModel.Tokens.Count);
        Props(deep).ContainsKey("options").ShouldBeFalse();
        Props(deep).ContainsKey("first").ShouldBeFalse();
        Props(deep)["tokens"]!["properties"]!.AsObject().Select(t => t.Key).ShouldBe(DisplayTreeSchema.LeanTokens, ignoreOrder: true);
        Props(deep).ContainsKey("property").ShouldBeTrue();
        Props(deep)["children"]!.AsObject().ContainsKey("maxItems").ShouldBeFalse();
    }

    [Fact]
    public void Roles_are_added_after_the_title_and_the_body_at_the_end()
    {
        var page = JsonNode.Parse("""
            { "id": "page", "kind": "stack", "children": [
              { "id": "kicker", "kind": "value", "property": "section", "as": "chips" },
              { "id": "t", "kind": "value", "property": "headline", "as": "heading" },
              { "id": "lead", "kind": "value", "property": "image", "as": "image" },
              { "id": "who", "kind": "value", "property": "author", "as": "text" } ] }
            """)!.AsObject();

        var (withDate, added) = DisplayTreeCheck.AddMissingRoles(News, page);
        added.ShouldBe(["date"]);
        ((JsonArray)withDate["children"]!).Select(n => n!["id"]!.GetValue<string>()).ShouldBe(["kicker", "t", "date", "lead", "who"]);

        DisplayTreeCheck.ShowsBody(withDate).ShouldBeFalse();
        var (withBody, bodyAdded) = DisplayTreeCheck.AddBody(News, withDate);
        bodyAdded.ShouldBeTrue();
        withBody["children"]!.AsArray().Last()!["kind"]!.GetValue<string>().ShouldBe("children");
        DisplayTreeCheck.AddBody(News, withBody).Added.ShouldBeFalse();
        DisplayTreeCheck.Check(News, "full-x", Trees(withBody)).Where(i => !i.Warning).ShouldBeEmpty();
    }
}
