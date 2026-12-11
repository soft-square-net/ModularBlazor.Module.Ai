using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Http;

/// <summary>The calls to Content (values), the Content Designer (design), and Search (grounding), over stub handlers.</summary>
public sealed class ComposeCallsTests
{
    private static readonly CallerCredentials Caller = new("Bearer t", "acme");
    private const string ContentId = "6f1c2a52-4b0e-4a8e-9a43-1f8f3b2c9d10";

    private const string PostSchema = """
        { "type": "object", "required": ["headline"], "properties": {
            "headline": { "type": "string", "title": "Headline", "maxLength": 120 },
            "summary": { "type": "string", "title": "Summary" },
            "seoKeywords": { "type": "string", "x-reference": "keyword" } } }
        """;

    private const string BlockSchema = """
        { "type": "object", "properties": { "text": { "type": "string", "contentMediaType": "text/html", "title": "Text" }, "count": { "type": "integer" } } }
        """;

    private const string Post = """
        { "id": 7, "version": 4, "title": "Floods", "richText": "full",
          "document": { "schemaId": "post.news", "schemaVersion": 2, "content": { "headline": "Floods hit", "summary": "" }, "style": { "layout": "wide" } } }
        """;

    private const string Content = $$"""
        { "id": "{{ContentId}}", "nodeId": "n1", "fieldKey": "block.text", "fieldVersion": 3, "version": 9, "richText": "basic", "archivedAt": null,
          "values": { "id": "n1", "schemaId": "block.text", "schemaVersion": 3, "content": { "text": "<p>Old</p>", "count": 2 }, "style": {} } }
        """;

    private static Stub Content_() => new(r => r.RequestUri!.AbsolutePath switch
    {
        "/api/content/posts/7" when r.Method == HttpMethod.Get => (HttpStatusCode.OK, Post),
        $"/api/content/contents/{ContentId}" when r.Method == HttpMethod.Get => (HttpStatusCode.OK, Content),
        "/api/dynamicfields/fields/post.news/versions/2" => (HttpStatusCode.OK, $$"""{ "contentSchema": {{PostSchema}} }"""),
        "/api/dynamicfields/fields/block.text/versions/3" => (HttpStatusCode.OK, $$"""{ "contentSchema": {{BlockSchema}} }"""),
        _ => (HttpStatusCode.OK, "{}")
    });

    private static ContentComposeValues Values(Stub stub)
    {
        var options = Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" });
        return new ContentComposeValues(new HttpClient(stub), options, new DynamicFieldsCatalog(new HttpClient(stub), options));
    }

    [Fact]
    public async Task Reads_a_post_root_value_with_the_posts_version_and_the_callers_rich_text_level()
    {
        var stub = Content_();

        var found = await Values(stub).ReadAsync(7, "prop:summary", null, Caller, CancellationToken.None);

        var value = found.Values.Single();
        value.Key.ShouldBe("summary");
        value.Label.ShouldBe("Summary");
        value.RichText.ShouldBeFalse();
        value.BaseVersion.ShouldBe(4);
        value.PostTitle.ShouldBe("Floods");
        stub.Seen.All(r => r.Headers.GetValues("Authorization").Single() == "Bearer t").ShouldBeTrue();
    }

    [Fact]
    public async Task Reads_the_rich_text_value_of_a_content_with_its_version_and_level_and_leaves_other_values_out()
    {
        var found = await Values(Content_()).ReadAsync(7, $"content:{ContentId}", null, Caller, CancellationToken.None);

        var value = found.Values.Single();
        value.Key.ShouldBe("text");
        value.RichText.ShouldBeTrue();
        value.Level.ShouldBe(RichLevel.Basic);
        value.Current.ShouldBe("<p>Old</p>");
        value.BaseVersion.ShouldBe(9);
    }

    [Theory]
    [InlineData("prop:seoKeywords")] // a reference is chosen with its picker
    [InlineData("prop:missing")]
    public async Task Values_that_are_not_text_are_refused(string part)
    {
        var found = await Values(Content_()).ReadAsync(7, part, null, Caller, CancellationToken.None);

        found.Values.ShouldBeEmpty();
        found.Code.ShouldBe("no-text");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_post_or_content_the_caller_may_not_see_is_not_found(HttpStatusCode status)
    {
        var stub = new Stub(_ => (status, "{}"));

        (await Values(stub).ReadAsync(7, "prop:summary", null, Caller, CancellationToken.None)).Code.ShouldBe("not-found");
        (await Values(stub).ReadAsync(7, $"content:{ContentId}", null, Caller, CancellationToken.None)).Code.ShouldBe("not-found");
    }

    [Fact]
    public async Task Saves_a_root_value_with_PUT_root_at_the_version_keeping_the_other_values_and_the_style()
    {
        var stub = Content_();
        var value = (await Values(stub).ReadAsync(7, "prop:summary", null, Caller, CancellationToken.None)).Values.Single();

        var saved = await Values(stub).SaveAsync(value, "New summary", Caller, CancellationToken.None);

        saved.Status.ShouldBe(ComposeSaveStatus.Saved);
        var put = stub.Seen.Select((r, i) => (r, i)).Single(x => x.r.Method == HttpMethod.Put);
        put.r.RequestUri!.AbsolutePath.ShouldBe("/api/content/posts/7/root");
        using var body = JsonDocument.Parse(stub.Bodies[put.i]!);
        body.RootElement.GetProperty("version").GetInt32().ShouldBe(4);
        body.RootElement.GetProperty("fieldVersion").GetInt32().ShouldBe(2);
        body.RootElement.GetProperty("content").GetProperty("summary").GetString().ShouldBe("New summary");
        body.RootElement.GetProperty("content").GetProperty("headline").GetString().ShouldBe("Floods hit");
        body.RootElement.GetProperty("style").GetProperty("layout").GetString().ShouldBe("wide");
    }

    [Fact]
    public async Task Saves_a_content_value_with_PUT_content_keeping_the_whole_node()
    {
        var stub = Content_();
        var value = (await Values(stub).ReadAsync(7, $"content:{ContentId}", null, Caller, CancellationToken.None)).Values.Single();

        var saved = await Values(stub).SaveAsync(value, "<p>New</p>", Caller, CancellationToken.None);

        saved.Status.ShouldBe(ComposeSaveStatus.Saved);
        var put = stub.Seen.Select((r, i) => (r, i)).Single(x => x.r.Method == HttpMethod.Put);
        put.r.RequestUri!.AbsolutePath.ShouldBe($"/api/content/contents/{ContentId}");
        using var body = JsonDocument.Parse(stub.Bodies[put.i]!);
        body.RootElement.GetProperty("version").GetInt32().ShouldBe(9);
        var node = body.RootElement.GetProperty("values");
        node.GetProperty("schemaId").GetString().ShouldBe("block.text");
        node.GetProperty("content").GetProperty("text").GetString().ShouldBe("<p>New</p>");
        node.GetProperty("content").GetProperty("count").GetInt32().ShouldBe(2);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, ComposeSaveStatus.Conflict)]
    [InlineData(HttpStatusCode.Forbidden, ComposeSaveStatus.Forbidden)]
    [InlineData(HttpStatusCode.UnprocessableEntity, ComposeSaveStatus.Invalid)]
    [InlineData(HttpStatusCode.BadRequest, ComposeSaveStatus.Invalid)]
    public async Task Contents_refusals_are_told_apart_with_their_reason(HttpStatusCode status, ComposeSaveStatus expected)
    {
        var stub = new Stub(r => r.Method == HttpMethod.Put ? (status, """{ "title": "Refused", "detail": "Not for you." }""") : Content_().Answer(r));
        var value = (await Values(stub).ReadAsync(7, "prop:summary", null, Caller, CancellationToken.None)).Values.Single();

        var saved = await Values(stub).SaveAsync(value, "New", Caller, CancellationToken.None);

        saved.Status.ShouldBe(expected);
        saved.Message.ShouldBe("Not for you.");
    }

    [Fact]
    public async Task Contents_first_problem_is_the_reason_when_it_sends_problems()
    {
        var stub = new Stub(r => r.Method == HttpMethod.Put
            ? (HttpStatusCode.UnprocessableEntity, """{ "problems": [ { "path": "/summary", "message": "Too long." } ] }""")
            : Content_().Answer(r));
        var value = (await Values(stub).ReadAsync(7, "prop:summary", null, Caller, CancellationToken.None)).Values.Single();

        (await Values(stub).SaveAsync(value, "New", Caller, CancellationToken.None)).Message.ShouldBe("Too long.");
    }

    [Fact]
    public async Task Content_failing_is_unavailable_not_a_refusal()
    {
        var stub = new Stub(r => r.Method == HttpMethod.Put ? (HttpStatusCode.InternalServerError, "{}") : Content_().Answer(r));
        var value = (await Values(stub).ReadAsync(7, "prop:summary", null, Caller, CancellationToken.None)).Values.Single();

        await Should.ThrowAsync<ModuleUnavailableException>(Values(stub).SaveAsync(value, "New", Caller, CancellationToken.None));
    }

    private const string Design = """
        { "draft": {
            "mobile": { "regions": [ { "id": "main", "kind": "Section", "tokens": { "width": "wide" } }, { "id": "col", "kind": "Column", "parentId": "main", "hidden": true } ],
                        "placements": [ { "part": "prop:headline", "regionId": "main", "tokens": { "tone": "accent" } }, { "part": "content:b1", "regionId": "col" } ] },
            "tablet": { "inheritsFrom": "Mobile" },
            "desktop": { "inheritsFrom": "Tablet" },
            "amp": { "inheritsFrom": "Mobile" } } }
        """;

    [Fact]
    public void Reads_the_parts_of_a_view_with_their_tokens_and_the_view_it_inherits()
    {
        var design = JsonSerializer.Deserialize<JsonElement>(Design);

        var mobile = ContentDesignerDesigns.Parse(design, "mobile")!;
        mobile.Parts.Select(p => p.Id).ShouldBe(["region:main", "region:col", "prop:headline", "content:b1"]);
        mobile.Parts[0].Tokens["width"].ShouldBe("wide");
        mobile.Parts[1].Hidden.ShouldBeTrue();
        mobile.Parts[1].Region.ShouldBe("main");
        mobile.Parts[2].Tokens["tone"].ShouldBe("accent");

        // A view that inherits shows the parts of the one it inherits, but is named for itself.
        var desktop = ContentDesignerDesigns.Parse(design, "desktop")!;
        desktop.View.ShouldBe("desktop");
        desktop.Parts.Count.ShouldBe(4);
        ContentDesignerDesigns.Parse(design, "watch").ShouldBeNull();
        ContentDesignerDesigns.Parse(JsonSerializer.Deserialize<JsonElement>("{}"), "mobile").ShouldBeNull();
    }

    // Views schema 2 (the Content Designer's independent views): mode and base; inheritsFrom is still written for Linked views.
    private const string SchemaTwo = """
        { "draft": { "schema": 2,
            "mobile": { "mode": "Own", "regions": [ { "id": "main", "kind": "Section" } ], "placements": [ { "part": "prop:headline", "regionId": "main" } ] },
            "tablet": { "mode": "Linked", "base": "Desktop" },
            "desktop": { "mode": "Own", "base": "Mobile", "baseVersion": "0123456789abcdef", "inheritsFrom": "Mobile",
                         "regions": [ { "id": "wide", "kind": "Section" } ], "placements": [ { "part": "prop:headline", "regionId": "wide" }, { "part": "body", "regionId": "wide" } ] },
            "amp": { "mode": "Linked", "inheritsFrom": "Mobile" } } }
        """;

    [Fact]
    public void Reads_mode_and_base_first_and_falls_back_to_inherits_from()
    {
        var design = JsonSerializer.Deserialize<JsonElement>(SchemaTwo);

        // An Own view shows its own copy: its base is where it was copied from, and a stray inheritsFrom is not followed.
        ContentDesignerDesigns.Parse(design, "desktop")!.Parts.Select(p => p.Id).ShouldBe(["region:wide", "prop:headline", "body"]);
        // A Linked view follows its base.
        var tablet = ContentDesignerDesigns.Parse(design, "tablet")!;
        tablet.View.ShouldBe("tablet");
        tablet.Parts.Select(p => p.Id).ShouldBe(["region:wide", "prop:headline", "body"]);
        // A Linked view without a base: inheritsFrom names the view it follows.
        ContentDesignerDesigns.Parse(design, "amp")!.Parts.Select(p => p.Id).ShouldBe(["region:main", "prop:headline"]);
    }

    [Theory]
    [InlineData("""{ "mode": "Linked", "base": "Tablet", "inheritsFrom": "Mobile" }""", "Tablet")]
    [InlineData("""{ "mode": "linked", "inheritsFrom": "Mobile" }""", "Mobile")]
    [InlineData("""{ "mode": "Own", "base": "Mobile", "inheritsFrom": "Mobile" }""", null)]
    [InlineData("""{ "inheritsFrom": "Desktop" }""", "Desktop")]
    [InlineData("""{ "regions": [] }""", null)]
    public void The_view_a_view_follows(string view, string? expected) =>
        ContentDesignerDesigns.LinkedTo(JsonSerializer.Deserialize<JsonElement>(view)).ShouldBe(expected);

    [Fact]
    public async Task A_design_the_caller_cannot_read_or_that_does_not_exist_is_null()
    {
        var reader = new ContentDesignerDesigns(new HttpClient(new Stub(_ => (HttpStatusCode.NotFound, "{}"))), Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" }));

        (await reader.ReadAsync(7, "mobile", Caller, CancellationToken.None)).ShouldBeNull();
    }

    private const string Related = """
        [ { "publicId": "a", "postId": 7, "title": [ { "text": "The post itself", "match": false } ], "snippet": [ { "text": "x", "match": false } ] },
          { "publicId": "b", "postId": 3, "title": [ { "text": "Delta ", "match": false }, { "text": "floods", "match": true } ],
            "snippet": [ { "text": "Villages ", "match": false }, { "text": "flooded", "match": true }, { "text": " in 2019.", "match": false } ] },
          { "publicId": "c", "postId": 4, "title": [], "snippet": [] } ]
        """;

    private static SearchGrounding Grounding(Stub stub) => new(new HttpClient(stub), Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" }));

    [Fact]
    public async Task Grounds_through_search_related_with_the_post_and_language_and_leaves_the_post_itself_out()
    {
        var stub = new Stub(_ => (HttpStatusCode.OK, Related));

        var passages = await Grounding(stub).PassagesAsync(new GroundingQuery(7, "Floods", "ar", 3), Caller, CancellationToken.None);

        passages.Count.ShouldBe(1);
        passages[0].Title.ShouldBe("Delta floods");
        passages[0].Text.ShouldBe("Villages flooded in 2019.");
        passages[0].PostId.ShouldBe(3);
        stub.Seen.Single().RequestUri!.AbsolutePath.ShouldBe("/api/search/related");
        using var body = JsonDocument.Parse(stub.Bodies[0]!);
        body.RootElement.GetProperty("postId").GetInt32().ShouldBe(7);
        body.RootElement.GetProperty("culture").GetString().ShouldBe("ar");
        stub.Seen.Single().Headers.GetValues("Authorization").Single().ShouldBe("Bearer t");
    }

    [Fact]
    public async Task A_post_that_is_not_in_the_index_yet_is_grounded_by_a_query_on_its_title()
    {
        var stub = new Stub(r => r.RequestUri!.AbsolutePath == "/api/search/related"
            ? (HttpStatusCode.NotFound, "{}")
            : (HttpStatusCode.OK, $$"""{ "page": 1, "pageSize": 4, "total": 2, "items": {{Related}} }"""));

        var passages = await Grounding(stub).PassagesAsync(new GroundingQuery(7, "Floods hit delta", "en", 3), Caller, CancellationToken.None);

        passages.Single().Title.ShouldBe("Delta floods");
        stub.Seen[1].RequestUri!.AbsolutePath.ShouldBe("/api/search/query");
        using var body = JsonDocument.Parse(stub.Bodies[1]!);
        body.RootElement.GetProperty("text").GetString().ShouldBe("Floods hit delta");
    }

    private const string Similar = """
        { "mode": "hybrid", "culture": "en", "posts": [],
          "passages": [ { "publicId": "a", "postId": 7, "title": "The post itself", "text": "own text", "score": 0.9 },
                        { "publicId": "b", "postId": 3, "title": "Delta floods", "text": "Villages flooded in 2019.", "score": 0.8 },
                        { "publicId": "c", "postId": 4, "title": "Empty", "text": "", "score": 0.7 } ] }
        """;

    [Fact]
    public async Task Grounds_through_similar_text_by_the_text_being_written_and_leaves_the_post_itself_out()
    {
        var stub = new Stub(_ => (HttpStatusCode.OK, Similar));
        var seed = "Floods hit the delta and families were moved to higher ground.";

        var passages = await Grounding(stub).PassagesAsync(new GroundingQuery(7, seed, "en", 3), Caller, CancellationToken.None);

        passages.Single().Title.ShouldBe("Delta floods");
        passages[0].Text.ShouldBe("Villages flooded in 2019.");
        passages[0].PostId.ShouldBe(3);
        stub.Seen.Single().RequestUri!.AbsolutePath.ShouldBe("/api/search/similar-text");
        using var body = JsonDocument.Parse(stub.Bodies[0]!);
        body.RootElement.GetProperty("text").GetString().ShouldBe(seed);
        body.RootElement.GetProperty("culture").GetString().ShouldBe("en");
        body.RootElement.GetProperty("maxPassages").GetInt32().ShouldBe(4);
        body.RootElement.GetProperty("maxPassageChars").GetInt32().ShouldBe(400);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task A_search_without_similar_text_is_served_by_the_s1_stand_in(HttpStatusCode missing)
    {
        var stub = new Stub(r => r.RequestUri!.AbsolutePath == "/api/search/similar-text" ? (missing, "{}") : (HttpStatusCode.OK, Related));

        var passages = await Grounding(stub).PassagesAsync(new GroundingQuery(7, "Floods hit the delta and families were moved.", "en", 3), Caller, CancellationToken.None);

        passages.Single().Title.ShouldBe("Delta floods");
        stub.Seen.Select(r => r.RequestUri!.AbsolutePath).ShouldBe(["/api/search/similar-text", "/api/search/related"]);
    }

    [Fact]
    public async Task A_refused_similar_text_is_no_grounding_and_no_second_call()
    {
        var stub = new Stub(_ => (HttpStatusCode.Forbidden, "{}"));

        var passages = await Grounding(stub).PassagesAsync(new GroundingQuery(7, "Floods hit the delta and families were moved.", "en", 3), Caller, CancellationToken.None);

        passages.ShouldBeEmpty();
        stub.Seen.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)] // no search.query
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Grounding_is_empty_when_search_cannot_answer(HttpStatusCode status)
    {
        (await Grounding(new Stub(_ => (status, "{}"))).PassagesAsync(new GroundingQuery(7, "x", "en", 3), Caller, CancellationToken.None)).ShouldBeEmpty();
    }

    /// <summary>Answers each request as the function says, and remembers the requests.</summary>
    private sealed class Stub(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];
        public List<string?> Bodies { get; } = [];

        public (HttpStatusCode Status, string Body) Answer(HttpRequestMessage request) => answer(request);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(ct));
            var (status, body) = answer(request);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
