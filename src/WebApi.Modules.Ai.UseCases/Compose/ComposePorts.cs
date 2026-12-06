using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Compose;

/// <summary>
/// One text value the assistant may write, read from Content as the caller: <see cref="Part"/> is <c>prop:{key}</c> (a root
/// value of the post) or <c>content:{id}</c> (a value of one of its contents), <see cref="Key"/> the value's key in the field.
/// <see cref="Current"/> is what is stored now (HTML for rich text). <see cref="BaseVersion"/> is the version Content checks a
/// save against (the content's, or the post's for a root value). <see cref="Level"/> is what the caller may do to rich text
/// (Content's <c>richText</c>); plain text has no level.
/// </summary>
public sealed record ComposeValue(int PostId, string Part, string Key, string Label, bool RichText, bool Required, int? MaxLength,
    string Current, int BaseVersion, RichLevel Level, string PostTitle, JsonElement Container, JsonElement Style, int FieldVersion);

/// <summary>The text values of a part (the picker's list), or why there are none.</summary>
public sealed record ComposeTargets(IReadOnlyList<ComposeValue> Values, string? Code = null, string? Message = null);

/// <summary>How a save through Content ended.</summary>
public enum ComposeSaveStatus
{
    Saved,

    /// <summary>The version moved (409): someone changed it meanwhile.</summary>
    Conflict,

    /// <summary>Content refused the caller (403): no right to edit this value, or to change its rich text.</summary>
    Forbidden,

    /// <summary>Content refused the text (400/422), with its reason.</summary>
    Invalid
}

public sealed record ComposeSaved(ComposeSaveStatus Status, string? Message = null);

/// <summary>Reads and writes the text values of posts and contents in Content, as the caller: their rights and Content's checks apply.</summary>
public interface IComposeValues
{
    /// <summary>
    /// The text values of <paramref name="part"/>: its single plain Text and RichText values. With <paramref name="key"/>: that
    /// one only. Empty, with a code (<c>not-found</c>, <c>no-text</c>, <c>unknown-field</c>) and a message, when there is none.
    /// </summary>
    Task<ComposeTargets> ReadAsync(int postId, string part, string? key, CallerCredentials caller, CancellationToken ct);

    /// <summary>Saves <paramref name="text"/> as the value, with the version read (Content answers 409 when it moved).</summary>
    Task<ComposeSaved> SaveAsync(ComposeValue value, string text, CallerCredentials caller, CancellationToken ct);
}

/// <summary>A passage of another post to ground a text in: its title and a capped piece of its text.</summary>
public sealed record GroundingPassage(string Title, string Text, int? PostId = null);

/// <summary>What to find passages for: the post being written (<see cref="PostId"/>), or text (<see cref="Text"/>), in <see cref="Culture"/>.</summary>
public sealed record GroundingQuery(int PostId, string Text, string Culture, int Take);

/// <summary>
/// Where the passages that ground a compose or rephrase come from. Today: Search's BM25 (<c>/api/search/related</c>); Search S2's
/// <c>similar-text</c> (embeddings) replaces it behind this interface, with no change to the capability. Best effort: no
/// Search, no index or no right to search is an empty list, never a failure.
/// </summary>
public interface IGroundingSource
{
    Task<IReadOnlyList<GroundingPassage>> PassagesAsync(GroundingQuery query, CallerCredentials caller, CancellationToken ct);
}
