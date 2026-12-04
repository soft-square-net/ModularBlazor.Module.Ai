using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Http;

/// <summary>The calls to Media's POST /api/media/files and Storage's GET /api/storage/items/{id}, over a stub handler.</summary>
public sealed class MediaFilesReaderTests
{
    private static readonly CallerCredentials Caller = new("Bearer t", "acme");
    private static readonly Guid FileId = Guid.Parse("6f1c2a52-4b0e-4a8e-9a43-1f8f3b2c9d10");
    private static readonly Guid FolderId = Guid.Parse("0b6a1d2e-7c55-4f3a-8e21-5d9c4b3a2f10");

    private static readonly string Files = $$"""
        [ { "fileId": "{{FileId}}", "fileName": "tower.jpg", "contentType": "image/jpeg", "kind": "Image", "size": 10,
            "folderId": "{{FolderId}}", "uploadedBy": "u", "uploadedAt": "2026-12-01T00:00:00Z",
            "texts": [ { "language": "ar", "description": "برج القاهرة", "altText": null, "caption": null, "credit": null } ],
            "keywords": [ { "conceptId": 4, "nameAr": "القاهرة", "nameEn": "Cairo" } ],
            "version": 3, "updatedAt": null, "updatedBy": null, "canEdit": true } ]
        """;

    private static readonly string Detail = $$"""
        { "item": { "id": "{{FileId}}" },
          "path": [ { "id": "{{Guid.NewGuid()}}", "name": "Photos", "role": "None" },
                    { "id": "{{FolderId}}", "name": "Cairo 2026", "role": "None" },
                    { "id": "{{FileId}}", "name": "tower.jpg", "role": "None" } ],
          "versions": [] }
        """;

    [Fact]
    public async Task Reads_the_file_from_Media_and_its_folders_from_Storage_as_the_caller()
    {
        var stub = new Stub(r => r.RequestUri!.AbsolutePath == "/api/media/files" ? (HttpStatusCode.OK, Files) : (HttpStatusCode.OK, Detail));

        var file = await Reader(stub).GetAsync(FileId, Caller, CancellationToken.None);

        file.ShouldNotBeNull();
        file.FileName.ShouldBe("tower.jpg");
        file.Kind.ShouldBe("Image");
        file.Version.ShouldBe(3);
        file.CanEdit.ShouldBeTrue();
        file.TextIn("ar")!.Description.ShouldBe("برج القاهرة");
        file.Keywords.Single().ConceptId.ShouldBe(4);
        file.Folders.ShouldBe(["Photos", "Cairo 2026"]);

        stub.Seen[0].Method.ShouldBe(HttpMethod.Post);
        stub.Seen[0].Headers.GetValues("Authorization").Single().ShouldBe("Bearer t");
        using (var body = JsonDocument.Parse(stub.Bodies[0]!))
            body.RootElement.GetProperty("fileIds").EnumerateArray().Single().GetGuid().ShouldBe(FileId);
        stub.Seen[1].RequestUri!.ToString().ShouldBe($"http://gateway/api/storage/items/{FileId}");
    }

    [Fact]
    public async Task Storage_failing_leaves_the_folders_out()
    {
        var stub = new Stub(r => r.RequestUri!.AbsolutePath == "/api/media/files" ? (HttpStatusCode.OK, Files) : (HttpStatusCode.Forbidden, "{}"));

        var file = await Reader(stub).GetAsync(FileId, Caller, CancellationToken.None);

        file.ShouldNotBeNull();
        file.Folders.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)] // Media not installed
    [InlineData(HttpStatusCode.Forbidden)] // no media.access
    public async Task Media_missing_or_refusing_is_no_file(HttpStatusCode status)
    {
        (await Reader(new Stub(_ => (status, "{}"))).GetAsync(FileId, Caller, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task A_file_left_out_of_the_answer_is_no_file()
    {
        (await Reader(new Stub(_ => (HttpStatusCode.OK, "[]"))).GetAsync(FileId, Caller, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task Media_failing_otherwise_is_unavailable()
    {
        await Should.ThrowAsync<ModuleUnavailableException>(() =>
            Reader(new Stub(_ => (HttpStatusCode.InternalServerError, "{}"))).GetAsync(FileId, Caller, CancellationToken.None));
    }

    private static MediaFilesReader Reader(Stub stub) =>
        new(new HttpClient(stub), Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" }));

    /// <summary>Answers each request as the function says, and remembers the requests.</summary>
    private sealed class Stub(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];
        public List<string?> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(ct));
            var (status, body) = answer(request);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
