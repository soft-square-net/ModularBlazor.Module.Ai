using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Http;

/// <summary>DynamicFields' kinds and displays, and Content's post features, over HTTP as the caller (a stub host).</summary>
public sealed class DynamicFieldsDisplaysTests
{
    private static readonly CallerCredentials Caller = new("Bearer t", "acme");
    private static readonly IOptions<AiOptions> Options = Microsoft.Extensions.Options.Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" });

    private const string Snapshot = """
        { "id": 9, "version": 3, "field": {
            "key": "post.video", "version": 3, "title": "Video", "schemaType": "VideoObject",
            "properties": [
              { "key": "headline", "label": "Title", "kind": "Text", "schemaProperty": "name" },
              { "key": "image", "label": "Thumbnail", "kind": 9, "schemaProperty": "thumbnailUrl" },
              { "key": "datePublished", "label": "Uploaded", "kind": "DateTime", "schemaProperty": "uploadDate" }
            ],
            "children": [ { "fieldKey": "block.body", "schemaProperty": "description" }, { "fieldKey": "" } ] } }
        """;

    [Fact]
    public async Task A_kind_is_read_at_its_newest_version_as_the_caller()
    {
        var stub = new Stub(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/dynamicfields/fields/post.video" => (HttpStatusCode.OK, """{ "key": "post.video", "latestVersion": 3 }"""),
            "/api/dynamicfields/fields/post.video/versions/3" => (HttpStatusCode.OK, Snapshot),
            _ => (HttpStatusCode.NotFound, "{}")
        });

        var kind = await new DynamicFieldsKinds(new HttpClient(stub), Options).GetAsync("post.video", null, Caller, CancellationToken.None);

        kind!.Key.ShouldBe("post.video");
        kind.Version.ShouldBe(3);
        kind.Property("image")!.Kind.ShouldBe("Asset"); // an older host's number
        kind.Property("headline")!.SchemaProperty.ShouldBe("name");
        kind.Children.Select(c => c.FieldKey).ShouldBe(["block.body"]);
        stub.Requests.ShouldAllBe(r => r.Headers.Authorization!.ToString() == "Bearer t");
        (await new DynamicFieldsKinds(new HttpClient(stub), Options).GetAsync("post.nope", null, Caller, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task A_draft_is_saved_with_version_zero_and_never_published()
    {
        var stub = new Stub(_ => (HttpStatusCode.OK, """{ "key": "full-visual", "version": 1, "warnings": [ { "path": "/trees/default", "message": "w" } ] }"""));
        var trees = new JsonObject { ["default"] = new JsonObject { ["id"] = "page", ["kind"] = "stack" } };

        var saved = await new DynamicFieldsDisplays(new HttpClient(stub), Options)
            .SaveDraftAsync("post.news", "full-visual", 0, new Dictionary<string, string> { ["ar"] = "مرئي" }, trees, Caller, CancellationToken.None);

        saved.ShouldBe(saved with { Saved = true, Conflict = false, Version = 1 });
        saved.Issues.Single().Message.ShouldBe("w");
        var request = stub.Requests.Single();
        request.Method.ShouldBe(HttpMethod.Put);
        request.RequestUri!.AbsolutePath.ShouldBe("/api/dynamicfields/fields/post.news/displays/full-visual/draft");
        var body = JsonDocument.Parse(stub.Bodies.Single()).RootElement;
        body.GetProperty("version").GetInt32().ShouldBe(0);
        body.GetProperty("draft").GetProperty("title").GetProperty("ar").GetString().ShouldBe("مرئي");
        body.GetProperty("draft").GetProperty("trees").GetProperty("default").GetProperty("kind").GetString().ShouldBe("stack");
        stub.Requests.ShouldNotContain(r => r.RequestUri!.AbsolutePath.Contains("publish"));
    }

    [Fact]
    public async Task A_conflict_and_a_refusal_come_back_as_such()
    {
        var conflict = await new DynamicFieldsDisplays(new HttpClient(new Stub(_ => (HttpStatusCode.Conflict, "{}"))), Options)
            .SaveDraftAsync("post.news", "full-x", 0, new Dictionary<string, string>(), [], Caller, CancellationToken.None);
        conflict.Conflict.ShouldBeTrue();
        conflict.Saved.ShouldBeFalse();

        var refused = await new DynamicFieldsDisplays(new HttpClient(new Stub(_ => (HttpStatusCode.BadRequest,
                """{ "title": "Invalid", "detail": "/trees/default/children/0/as: 'headline' is Text; show it as text, heading; not 'image'.; /trees/default: A page (full-x) display shows the byline" }"""))), Options)
            .SaveDraftAsync("post.news", "full-x", 0, new Dictionary<string, string>(), [], Caller, CancellationToken.None);
        refused.Saved.ShouldBeFalse();
        refused.Issues.Select(i => i.Path).ShouldBe(["/trees/default/children/0/as", "/trees/default"]);

        await Should.ThrowAsync<ModuleUnavailableException>(() => new DynamicFieldsDisplays(new HttpClient(new Stub(_ => (HttpStatusCode.Forbidden, "{}"))), Options)
            .SaveDraftAsync("post.news", "full-x", 0, new Dictionary<string, string>(), [], Caller, CancellationToken.None));
    }

    [Fact]
    public void A_problems_errors_win_over_its_detail()
    {
        var issues = DynamicFieldsDisplays.Issues(JsonDocument.Parse("""{ "detail": "x", "errors": { "/trees/default": [ "/trees/default/kind: bad kind", "plain" ] } }""").RootElement);

        issues.ShouldBe([new FieldIssue("/trees/default/kind", "bad kind"), new FieldIssue("/trees/default", "plain")]);
        DynamicFieldsDisplays.Issues(JsonDocument.Parse("[]").RootElement).Single().Path.ShouldBe("/");
    }

    [Fact]
    public async Task Displays_are_listed_and_read_without_nulls()
    {
        var stub = new Stub(request => request.RequestUri!.PathAndQuery switch
        {
            "/api/dynamicfields/fields/post.news/displays" => (HttpStatusCode.OK,
                """[ { "key": "full", "title": { "en": "Standard" }, "latestRevision": 2, "hasDraftChanges": false, "updatedAt": "2026-12-01T00:00:00Z", "version": 4 }, { "key": null } ]"""),
            "/api/dynamicfields/fields/post.news/displays/full?draft=true" => (HttpStatusCode.OK,
                """{ "key": "full", "title": { "en": "Standard", "ar": null }, "isDraft": true, "revision": 2, "trees": { "default": { "id": "page", "kind": "stack", "tokens": null, "children": [ { "id": "t", "kind": "value", "property": "headline", "as": "heading", "if": null } ] } } }"""),
            _ => (HttpStatusCode.NotFound, "{}")
        });
        var displays = new DynamicFieldsDisplays(new HttpClient(stub), Options);

        var list = await displays.ListAsync("post.news", Caller, CancellationToken.None);
        list.Single().Key.ShouldBe("full");
        list.Single().LatestRevision.ShouldBe(2);

        var full = await displays.GetAsync("post.news", "full", true, Caller, CancellationToken.None);
        full!.IsDraft.ShouldBeTrue();
        full.Title.Keys.ShouldBe(["en"]);
        full.Trees.ToJsonString().ShouldNotContain("null");
        (await displays.GetAsync("post.news", "card", false, Caller, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task A_posts_features_are_read_from_content_as_counts()
    {
        var stub = new Stub(request => request.RequestUri!.AbsolutePath == "/api/content/posts/7"
            ? (HttpStatusCode.OK, """{ "id": 7, "document": { "schemaId": "post.photo-story", "content": { "headline": "صور" }, "children": [ { "schemaId": "block.image" }, { "schemaId": "block.image" } ] } }""")
            : (HttpStatusCode.NotFound, "{}"));

        var features = await new ContentPostFeatures(new HttpClient(stub), Options).GetAsync(7, "ar", Caller, CancellationToken.None);

        features!.Kind.ShouldBe("post.photo-story");
        features.Images.ShouldBe(2);
        features.Words.ShouldBe(1);
        (await new ContentPostFeatures(new HttpClient(stub), Options).GetAsync(8, "ar", Caller, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task The_dry_run_is_asked_for_a_published_page_and_its_errors_and_warnings_come_back()
    {
        var stub = new Stub(_ => (HttpStatusCode.OK, """
            { "valid": false, "publishing": true, "checkedThrough": 3,
              "errors": [ { "path": "/trees/default", "message": "A page (full-x) display shows the byline", "warning": false } ],
              "warnings": [ { "path": "/trees/default/children/2", "message": "never shown", "warning": true } ],
              "draft": {} }
            """));
        var checker = new DynamicFieldsDisplayChecker(new HttpClient(stub), Options);
        var trees = new JsonObject { ["default"] = new JsonObject { ["id"] = "page", ["kind"] = "stack" } };

        var issues = await checker.CheckAsync(Kind, "full-x", new Dictionary<string, string> { ["ar"] = "س" }, trees, Caller, CancellationToken.None);

        issues.ShouldBe([new TreeIssue("/trees/default", "A page (full-x) display shows the byline"), new TreeIssue("/trees/default/children/2", "never shown", true)]);
        checker.UsedFallback.ShouldBeFalse();
        var request = stub.Requests.Single();
        request.Method.ShouldBe(HttpMethod.Post);
        request.RequestUri!.PathAndQuery.ShouldBe("/api/dynamicfields/fields/post.news/displays/full-x/check?publishing=true");
        request.Headers.Authorization!.ToString().ShouldBe("Bearer t");
        var body = JsonDocument.Parse(stub.Bodies.Single()).RootElement;
        body.GetProperty("title").GetProperty("ar").GetString().ShouldBe("س");
        body.GetProperty("trees").GetProperty("default").GetProperty("kind").GetString().ShouldBe("stack");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task A_DynamicFields_without_the_dry_run_is_checked_with_the_local_rules(HttpStatusCode status)
    {
        var checker = new DynamicFieldsDisplayChecker(new HttpClient(new Stub(_ => (status, "{}"))), Options);
        var trees = new JsonObject { ["default"] = new JsonObject { ["id"] = "page", ["kind"] = "stack", ["children"] = new JsonArray(
            new JsonObject { ["id"] = "t", ["kind"] = "value", ["property"] = "headline", ["as"] = "heading" }) } };

        var issues = await checker.CheckAsync(Kind, "full-x", new Dictionary<string, string> { ["en"] = "X" }, trees, Caller, CancellationToken.None);

        checker.UsedFallback.ShouldBeTrue();
        issues.ShouldContain(i => i.Message.Contains("lead image") && !i.Warning);
    }

    [Fact]
    public void A_dry_run_that_says_invalid_without_errors_is_still_invalid()
    {
        DynamicFieldsDisplayChecker.Issues(JsonDocument.Parse("""{ "valid": false, "errors": [], "warnings": [] }""").RootElement)
            .Single().Warning.ShouldBeFalse();
        DynamicFieldsDisplayChecker.Issues(JsonDocument.Parse("""{ "valid": true, "errors": [], "warnings": [] }""").RootElement).ShouldBeEmpty();
    }

    private static readonly KindShape Kind = new("post.news", 3, "News", "NewsArticle",
    [
        new KindProperty("headline", "Headline", "Text", "headline"), new KindProperty("image", "Image", "Asset", "image"),
        new KindProperty("author", "Author", "Text", "author"), new KindProperty("datePublished", "Published", "DateTime", "datePublished")
    ], [new KindChild("block.body", "articleBody")]);

    private sealed class Stub(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (request.Content is not null) Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            var (status, body) = answer(request);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
