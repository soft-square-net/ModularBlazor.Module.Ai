using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Compose;

public sealed class RichTextRulesTests
{
    [Theory]
    [InlineData("<p>Hi <strong>there</strong></p>", RichLevel.Basic, "<p>Hi <strong>there</strong></p>")]
    [InlineData("<h2>T</h2><p>x</p>", RichLevel.Basic, "T<p>x</p>")]
    [InlineData("<h2>T</h2><p>x</p>", RichLevel.Full, "<h2>T</h2><p>x</p>")]
    [InlineData("<h1>T</h1>", RichLevel.Full, "T")]
    [InlineData("<ul><li>a</li><li>b</li></ul>", RichLevel.Basic, "ab")]
    [InlineData("<ul><li>a</li></ul>", RichLevel.Full, "<ul><li>a</li></ul>")]
    [InlineData("a<br/>b", RichLevel.Basic, "a<br>b")]
    [InlineData("<p style=\"color:red\" class=\"x\">Hi</p>", RichLevel.Basic, "<p>Hi</p>")]
    [InlineData("<script>alert(1)</script>text<style>p{}</style>", RichLevel.Full, "text")]
    [InlineData("<!-- note -->text", RichLevel.Full, "text")]
    [InlineData("<iframe src=\"//x\"></iframe><p>ok</p>", RichLevel.Full, "<p>ok</p>")]
    public void Keeps_only_the_tags_the_level_allows(string html, RichLevel level, string expected) =>
        RichTextRules.Clean(html, level).ShouldBe(expected);

    [Theory]
    [InlineData("<a href=\"https://x.test/a?b=1&amp;c=2\">x</a>", "<a href=\"https://x.test/a?b=1&amp;c=2\" rel=\"noopener\">x</a>")]
    [InlineData("<a href=\"/news/1\">x</a>", "<a href=\"/news/1\">x</a>")]
    [InlineData("<a href=\"mailto:a@b.test\">x</a>", "<a href=\"mailto:a@b.test\">x</a>")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "<a>x</a>")]
    [InlineData("<a href=\"//evil.test\">x</a>", "<a>x</a>")]
    [InlineData("<a onclick=\"x()\">x</a>", "<a>x</a>")]
    public void Only_a_safe_href_survives_on_a_link(string html, string expected) =>
        RichTextRules.Clean(html, RichLevel.Full).ShouldBe(expected);

    [Fact]
    public void No_right_means_plain_text() => RichTextRules.Clean("<p>Hi <b>there</b></p>", RichLevel.None).ShouldBe("Hi there");

    [Theory]
    [InlineData("<p>One</p><p>Two &amp; three</p>", "One\nTwo & three")]
    [InlineData("a<br>b", "a\nb")]
    [InlineData("  plain   text ", "plain text")]
    [InlineData("<script>x</script>kept", "kept")]
    [InlineData("", "")]
    public void Plain_text_has_no_markup_and_keeps_paragraphs(string html, string expected) =>
        RichTextRules.Plain(html).ShouldBe(expected);

    [Theory]
    [InlineData("<p>x</p>", false)]
    [InlineData("<p><strong>x</strong></p>", false)]
    [InlineData("<p><a href=\"/x\">x</a></p>", true)]
    [InlineData("<h3>x</h3>", true)]
    [InlineData("<ul><li>x</li></ul>", true)]
    [InlineData("<blockquote>x</blockquote>", true)]
    [InlineData("", false)]
    public void Knows_the_formatting_a_basic_caller_must_leave_alone(string html, bool expected) =>
        RichTextRules.HasFullFormatting(html).ShouldBe(expected);

    [Theory]
    [InlineData("full", RichLevel.Full)]
    [InlineData("Basic", RichLevel.Basic)]
    [InlineData("none", RichLevel.None)]
    [InlineData(null, RichLevel.None)]
    [InlineData("admin", RichLevel.None)]
    public void Reads_the_level_Content_reports(string? text, RichLevel expected) => RichTextRules.Parse(text).ShouldBe(expected);
}

public sealed class TextSchemaTests
{
    private static JsonElement Schema(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    [Fact]
    public void Lists_only_single_plain_text_and_rich_text_values()
    {
        var schema = Schema("""
            { "type": "object", "required": ["headline"], "properties": {
              "headline": { "type": "string", "title": "Headline", "maxLength": 120 },
              "summary": { "type": "string", "title": "Summary" },
              "body": { "type": "string", "contentMediaType": "text/html", "title": "Body" },
              "published": { "type": "string", "format": "date-time" },
              "home": { "type": "string", "format": "uri", "pattern": "^https?://" },
              "kind": { "enum": ["a", "b"] },
              "count": { "type": "integer" },
              "tags": { "type": "array", "items": { "type": "string" } },
              "keywords": { "type": "string", "x-reference": "keyword" },
              "category": { "type": "object", "x-lookup": "categories" },
              "photo": { "type": "string", "x-reference": "asset" }
            } }
            """);

        var values = TextSchema.Values(schema);

        values.Select(v => (v.Key, v.RichText)).ShouldBe([("headline", false), ("summary", false), ("body", true)]);
        values[0].Label.ShouldBe("Headline");
        values[0].Required.ShouldBeTrue();
        values[0].MaxLength.ShouldBe(120);
        values[1].Required.ShouldBeFalse();
    }

    [Fact]
    public void A_schema_with_no_properties_has_no_values()
    {
        TextSchema.Values(Schema("{}")).ShouldBeEmpty();
        TextSchema.Values(Schema("[]")).ShouldBeEmpty();
    }
}

public sealed class ThinkFilterTests
{
    [Fact]
    public void Passes_text_through_untouched()
    {
        var filter = new ThinkFilter();
        (filter.Push("Hello ") + filter.Push("world") + filter.Flush()).ShouldBe("Hello world");
    }

    [Fact]
    public void Removes_a_think_block_in_one_piece()
    {
        var filter = new ThinkFilter();
        (filter.Push("<think>plan the text</think>Answer.") + filter.Flush()).ShouldBe("Answer.");
    }

    [Fact]
    public void Removes_a_think_block_whose_tags_are_cut_across_pieces()
    {
        var filter = new ThinkFilter();
        var shown = new[] { "<", "thi", "nk>plan", " it</thi", "nk>", "Ans", "wer" }.Select(filter.Push).Append(filter.Flush());
        string.Concat(shown).ShouldBe("Answer");
    }

    [Fact]
    public void A_less_than_sign_that_is_not_a_tag_is_kept()
    {
        var filter = new ThinkFilter();
        (filter.Push("3 < 4 and <b>bold</b>") + filter.Flush()).ShouldBe("3 < 4 and <b>bold</b>");
        var held = new ThinkFilter();
        (held.Push("a <thi") + held.Flush()).ShouldBe("a <thi");
    }

    [Fact]
    public void An_unfinished_think_block_shows_nothing()
    {
        var filter = new ThinkFilter();
        (filter.Push("before <think>never closed") + filter.Flush()).ShouldBe("before ");
    }
}

public class JsonTextStreamTests
{
    private static string Read(params string[] pieces)
    {
        var stream = new JsonTextStream();
        return string.Concat(pieces.Select(stream.Push));
    }

    [Fact]
    public void Reads_the_text_value_as_it_arrives()
    {
        Read("{\"te", "xt\": \"Hel", "lo wor", "ld\"}").ShouldBe("Hello world");
    }

    [Fact]
    public void Decodes_escapes_also_when_cut_across_pieces()
    {
        Read("""{"text":"a\""", """nb \"q\" \u06""", """27\u0644 \\ end"}""").ShouldBe("a" + (char)10 + "b " + (char)34 + "q" + (char)34 + " " + (char)0x627 + (char)0x644 + " " + (char)92 + " end");
    }

    [Fact]
    public void Stops_at_the_closing_quote_and_ignores_what_follows()
    {
        var stream = new JsonTextStream();
        stream.Push("{\"text\":\"one\",\"other\":\"two\"}").ShouldBe("one");
        stream.Complete.ShouldBeTrue();
    }

    [Fact]
    public void Plain_text_is_not_started()
    {
        var stream = new JsonTextStream();
        stream.Push("Okay, let me think about this.").ShouldBe("");
        stream.Started.ShouldBeFalse();
    }

    [Fact]
    public void Reads_a_pretty_printed_object()
    {
        Read("{\n  \"text\": \"Hi\"\n}").ShouldBe("Hi");
    }
}
