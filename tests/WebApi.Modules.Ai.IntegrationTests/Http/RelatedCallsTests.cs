using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.UseCases;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Http;

/// <summary>A3's two calls: Search's similar-text for the nearest posts and Keywords' lookup for concept names, over a stub handler.</summary>
public sealed class RelatedCallsTests
{
    private static readonly CallerCredentials Caller = new("Bearer t", "acme");
    private const string Text = "Heavy rain flooded the streets of Alexandria on Monday and the council opened shelters.";

    [Fact]
    public async Task Similar_posts_are_asked_as_the_caller_and_come_back_in_search_order_without_the_post_itself()
    {
        var stub = new Stub(HttpStatusCode.OK, """
            { "mode": "hybrid", "culture": "en",
              "passages": [ { "postId": 4, "text": "x" } ],
              "posts": [ { "postId": 4, "score": 0.9 }, { "postId": 7, "score": 0.8 }, { "postId": 4, "score": 0.7 }, { "postId": 9, "score": 0.6 }, { "postId": 11, "score": 0.5 } ] }
            """);

        var ids = await Similar(stub).PostsAsync(Text, exceptPostId: 7, take: 2, Caller, CancellationToken.None);

        ids.ShouldBe([4, 9]);
        stub.Seen!.Method.ShouldBe(HttpMethod.Post);
        stub.Seen.RequestUri!.ToString().ShouldBe("http://gateway/api/search/similar-text");
        stub.Seen.Headers.GetValues("Authorization").Single().ShouldBe("Bearer t");
        using var body = JsonDocument.Parse(stub.Body!);
        body.RootElement.GetProperty("text").GetString().ShouldBe(Text);
        body.RootElement.GetProperty("maxPosts").GetInt32().ShouldBe(3); // one more than asked: the post's own published copy
        body.RootElement.TryGetProperty("culture", out _).ShouldBeFalse(); // Search reads the text's language
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)] // Search without S2, or not installed
    [InlineData(HttpStatusCode.Forbidden)] // no search.query
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Search_missing_or_refusing_is_no_posts(HttpStatusCode status) =>
        (await Similar(new Stub(status, "{}")).PostsAsync(Text, 1, 5, Caller, CancellationToken.None)).ShouldBeEmpty();

    [Fact]
    public async Task Unreachable_garbage_and_too_short_texts_are_no_posts_and_no_call()
    {
        (await Similar(new Stub(null, "")).PostsAsync(Text, 1, 5, Caller, CancellationToken.None)).ShouldBeEmpty();
        (await Similar(new Stub(HttpStatusCode.OK, "<html>")).PostsAsync(Text, 1, 5, Caller, CancellationToken.None)).ShouldBeEmpty();
        var stub = new Stub(HttpStatusCode.OK, "{}");
        (await Similar(stub).PostsAsync("short", 1, 5, Caller, CancellationToken.None)).ShouldBeEmpty();
        stub.Seen.ShouldBeNull();
    }

    [Fact]
    public async Task Concept_names_are_looked_up_by_id_in_the_language_asked()
    {
        var stub = new Stub(HttpStatusCode.OK, """
            [ { "id": 10, "slug": "floods", "type": "Thing", "name": "سيول", "languages": ["ar"], "alternateNames": [], "status": "active", "version": 1 },
              { "id": 11, "slug": "rain", "type": "Thing", "name": "", "languages": [], "alternateNames": [], "status": "active", "version": 1 } ]
            """);

        var concepts = await Keywords(stub).LookupAsync([10, 11], "ar", Caller, CancellationToken.None);

        stub.Seen!.Method.ShouldBe(HttpMethod.Get);
        stub.Seen.RequestUri!.ToString().ShouldBe("http://gateway/api/keywords/concepts/lookup?ids=10&ids=11&language=ar");
        stub.Seen.Headers.GetValues("Authorization").Single().ShouldBe("Bearer t");
        concepts.ShouldNotBeNull();
        concepts.Single().Id.ShouldBe(10);
        concepts.Single().Name.ShouldBe("سيول");
        concepts.Single().Slug.ShouldBe("floods");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Keywords_missing_or_refusing_is_no_names(HttpStatusCode status) =>
        (await Keywords(new Stub(status, "{}")).LookupAsync([1], "en", Caller, CancellationToken.None)).ShouldBeNull();

    [Fact]
    public async Task Nothing_to_look_up_asks_nothing()
    {
        var stub = new Stub(HttpStatusCode.OK, "[]");
        (await Keywords(stub).LookupAsync([], "en", Caller, CancellationToken.None)).ShouldBeEmpty();
        stub.Seen.ShouldBeNull();
    }

    private static SearchSimilarPosts Similar(Stub stub) =>
        new(new HttpClient(stub), Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" }));

    private static KeywordsMatcher Keywords(Stub stub) =>
        new(new HttpClient(stub), Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" }));

    private sealed class Stub(HttpStatusCode? status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            if (status is not { } code) throw new HttpRequestException("Connection refused.");
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
