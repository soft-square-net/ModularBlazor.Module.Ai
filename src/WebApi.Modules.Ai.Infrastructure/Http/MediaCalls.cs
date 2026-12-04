using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Media;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;

/// <summary>
/// <see cref="IMediaReader"/> over Media's <c>POST /api/media/files</c> (the file's texts, keywords, version and whether
/// the caller may describe it; a file the caller cannot see in Storage is left out of the answer) and Storage's
/// <c>GET /api/storage/items/{id}</c> (the folder names, context only: any failure there leaves them out). Media not
/// installed (404) or refusing the caller (403) is null; anything else unexpected is unavailable.
/// </summary>
public sealed class MediaFilesReader(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IMediaReader
{
    protected override string Module => "Media";

    public async Task<MediaForAi?> GetAsync(Guid fileId, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/media/files", new { fileIds = new[] { fileId } }, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        EnsureAnswered(response);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        var file = Read(() => Parse(body, fileId));
        return file is null ? null : file with { Folders = await FoldersAsync(fileId, caller, ct) };
    }

    /// <summary>The file in Media's answer (a list of files), or null when it is not there.</summary>
    public static MediaForAi? Parse(JsonElement files, Guid fileId)
    {
        foreach (var file in files.EnumerateArray())
        {
            if (file.GetProperty("fileId").GetGuid() != fileId) continue;
            return new MediaForAi(
                fileId,
                file.GetProperty("fileName").GetString() ?? "",
                String(file, "contentType"),
                file.TryGetProperty("kind", out var kind) ? kind.ValueKind == JsonValueKind.String ? kind.GetString()! : kind.ToString() : "Other",
                file.GetProperty("version").GetInt32(),
                file.TryGetProperty("canEdit", out var canEdit) && canEdit.ValueKind == JsonValueKind.True,
                [.. Array(file, "texts").Select(t => new MediaTextForAi(t.GetProperty("language").GetString() ?? "",
                    String(t, "description"), String(t, "altText"), String(t, "caption"), String(t, "credit")))],
                [.. Array(file, "keywords").Select(k => new MediaKeywordForAi(k.GetProperty("conceptId").GetInt32(),
                    String(k, "nameAr"), String(k, "nameEn")))],
                []);
        }
        return null;
    }

    /// <summary>The names in Storage's path of the item (outermost first, the item itself left out); empty on any failure.</summary>
    private async Task<IReadOnlyList<string>> FoldersAsync(Guid fileId, CallerCredentials caller, CancellationToken ct)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, $"/api/storage/items/{fileId}", null, caller, ct);
            if (!response.IsSuccessStatusCode) return [];
            return Folders(await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct), fileId);
        }
        catch (Exception e) when (e is ModuleUnavailableException or JsonException or NotSupportedException or InvalidOperationException
                                      or KeyNotFoundException)
        {
            return [];
        }
    }

    public static IReadOnlyList<string> Folders(JsonElement detail, Guid fileId) =>
        detail.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.Array
            ? [.. path.EnumerateArray()
                .Where(c => !(c.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetGuid() == fileId))
                .Select(c => String(c, "name"))
                .OfType<string>()
                .Where(n => n.Length > 0)
                .TakeLast(5)]
            : [];

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
