using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Patches;

/// <summary>
/// One suggestion, for the editor to preview and apply. The assistant never writes anything itself: each
/// <see cref="Target"/> has one applier, in the module that owns the data, which saves through that module's own endpoint
/// with <see cref="BaseVersion"/> for its 409 check.
/// <list type="bullet">
/// <item><c>values</c> (<see cref="Values"/>): values of a post's value group, opened in DynamicFields' editor and saved as a
/// new revision of the post.</item>
/// <item><c>layout</c> (<see cref="Layout"/>): theme-token changes in one studio view, applied on the studio's undo stack (A2).</item>
/// <item><c>placement</c> (<see cref="Placement"/>): a content to attach to a region (A2/S2).</item>
/// <item><c>keywords</c> (<see cref="Keywords"/>): keyword names the model proposed (candidates), for the editor to choose
/// with the Keywords lookup; matched to concepts once Keywords can (A0-K).</item>
/// </list>
/// </summary>
public sealed record SuggestionPatch(
    string Id,
    string Target,
    int PostId,
    int BaseVersion,
    ValuesPatch? Values = null,
    LayoutPatch? Layout = null,
    PlacementPatch? Placement = null,
    KeywordsPatch? Keywords = null,
    string? Rationale = null,
    double? Confidence = null);

/// <summary>The targets of <see cref="SuggestionPatch"/>.</summary>
public static class PatchTargets
{
    public const string Values = "values";
    public const string Layout = "layout";
    public const string Placement = "placement";
    public const string Keywords = "keywords";
}

/// <summary>
/// Proposed values of one value group (<see cref="Group"/>, e.g. <c>seo</c>) of a node (<see cref="NodeId"/>; null: the
/// post's root). <see cref="Set"/> has only the group's keys; <see cref="Current"/> has their values now, for the diff.
/// <see cref="Culture"/>: the language the values are written in. <see cref="Titles"/>: each key's title in the field's
/// schema, to label the values as the field's editor does (a key without a title is left out).
/// </summary>
public sealed record ValuesPatch(string Group, string? NodeId, string FieldKey, int FieldVersion, string Culture, JsonElement Set,
    JsonElement Current, IReadOnlyDictionary<string, string>? Titles = null);

/// <summary>Token changes in one view (<c>Mobile</c>, <c>Tablet</c>, <c>Desktop</c>, <c>AMP</c>).</summary>
public sealed record LayoutPatch(string View, IReadOnlyList<LayoutOp> Ops);

/// <summary>One change: <c>setToken</c> (a theme token of the part at <see cref="Path"/>), or <c>setText</c>.</summary>
public sealed record LayoutOp(string Op, string Path, string? Token = null, JsonElement? Value = null);

/// <summary>Attach <see cref="ContentId"/> to the region <see cref="RegionId"/>.</summary>
public sealed record PlacementPatch(string RegionId, Guid ContentId);

/// <summary>Existing concepts to tag the post with, and labels that match no concept yet (for an editor to create or drop).</summary>
public sealed record KeywordsPatch(IReadOnlyList<int> ConceptIds, IReadOnlyList<KeywordCandidate> Candidates);

public sealed record KeywordCandidate(string Label, string Culture);

/// <summary>A problem found in a suggestion (a validation issue that remained) or with the request (no seo values).</summary>
public sealed record AiIssue(string Code, string Message, string? Path = null);
