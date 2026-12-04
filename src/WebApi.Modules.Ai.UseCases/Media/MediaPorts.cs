namespace soft.square.net.WebApi.Modules.Ai.UseCases.Media;

/// <summary>
/// A file as the assistant reads it: from Media's <c>POST /api/media/files</c> (its name, type, texts, keywords, the Media
/// <see cref="Version"/> and whether the caller may describe it) and Storage's <c>GET /api/storage/items/{id}</c> (the
/// names of the folders it is in, outermost first; empty when Storage did not say).
/// </summary>
public sealed record MediaForAi(
    Guid FileId,
    string FileName,
    string? ContentType,
    string Kind,
    int Version,
    bool CanEdit,
    IReadOnlyList<MediaTextForAi> Texts,
    IReadOnlyList<MediaKeywordForAi> Keywords,
    IReadOnlyList<string> Folders)
{
    public MediaTextForAi? TextIn(string language) =>
        Texts.FirstOrDefault(t => string.Equals(t.Language, language, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A file's texts in one language (<c>ar</c> or <c>en</c>).</summary>
public sealed record MediaTextForAi(string Language, string? Description, string? AltText, string? Caption, string? Credit);

/// <summary>A keyword the file carries: the Keywords concept and its names.</summary>
public sealed record MediaKeywordForAi(int ConceptId, string? NameAr, string? NameEn);

/// <summary>Reads files from Media (and their folders from Storage), as the caller: their permissions apply.</summary>
public interface IMediaReader
{
    /// <summary>The file, or null when it does not exist, Media is not installed or the caller may not see it.</summary>
    Task<MediaForAi?> GetAsync(Guid fileId, CallerCredentials caller, CancellationToken ct);
}
