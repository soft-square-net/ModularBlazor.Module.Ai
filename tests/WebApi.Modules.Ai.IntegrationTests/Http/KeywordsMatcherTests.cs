using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Http;

/// <summary>The call to Keywords' POST /api/keywords/concepts/match, over a stub handler.</summary>
public sealed class KeywordsMatcherTests
{
    private static readonly CallerCredentials Caller = new("Bearer t", "acme");
    private static readonly ConceptMatchRequest Request = new(["القاهرة", "Floods"], "ar");

    [Fact]
    public async Task Sends_the_terms_as_the_caller_and_reads_the_matches()
    {
        var stub = new Stub(HttpStatusCode.OK, """
            [ { "term": "القاهرة", "exact": true, "matches": [ { "id": 2, "name": "القاهرة", "type": "Place", "slug": "cairo", "score": 1.0 } ] },
              { "term": "Floods", "exact": false, "matches": [] } ]
            """);

        var result = await Matcher(stub).MatchAsync(Request, Caller, CancellationToken.None);

        stub.Seen!.Method.ShouldBe(HttpMethod.Post);
        stub.Seen.RequestUri!.ToString().ShouldBe("http://gateway/api/keywords/concepts/match");
        stub.Seen.Headers.GetValues("Authorization").Single().ShouldBe("Bearer t");
        using (var body = JsonDocument.Parse(stub.Body!))
        {
            body.RootElement.GetProperty("terms").EnumerateArray().Select(t => t.GetString()).ShouldBe(["القاهرة", "Floods"]);
            body.RootElement.GetProperty("language").GetString().ShouldBe("ar");
        }

        result.ShouldNotBeNull();
        result[0].Exact.ShouldBeTrue();
        result[0].Matches.Single().Slug.ShouldBe("cairo");
        result[1].Matches.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)] // Keywords not installed
    [InlineData(HttpStatusCode.Forbidden)] // no keywords.read
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Keywords_missing_or_refusing_is_no_answer(HttpStatusCode status)
    {
        (await Matcher(new Stub(status, "{}")).MatchAsync(Request, Caller, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task An_answer_it_does_not_understand_is_no_answer()
    {
        (await Matcher(new Stub(HttpStatusCode.OK, "<html>")).MatchAsync(Request, Caller, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task Unreachable_is_no_answer()
    {
        (await Matcher(new Stub(null, "")).MatchAsync(Request, Caller, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task No_gateway_is_no_answer()
    {
        var matcher = new KeywordsMatcher(new HttpClient(new Stub(HttpStatusCode.OK, "[]")), Options.Create(new AiOptions()));
        (await matcher.MatchAsync(Request, Caller, CancellationToken.None)).ShouldBeNull();
    }

    private static KeywordsMatcher Matcher(Stub stub) =>
        new(new HttpClient(stub), Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" }));

    /// <summary>Answers every request with one status and body; a null status throws as an unreachable server does.</summary>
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
