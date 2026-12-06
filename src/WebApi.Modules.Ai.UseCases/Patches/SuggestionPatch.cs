using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Patches;

/// <summary>
/// One suggestion, for the editor to preview and apply. The assistant never writes anything itself: each
/// <see cref="Target"/> has one applier, in the module that owns the data, which saves through that module's own endpoint
/// with <see cref="BaseVersion"/> for its 409 check.
/// <list type="bullet">
/// <item><c>values</c> (<see cref="Values"/>): values of a post's value group, opened in DynamicFields' editor and saved as a
/// new revision of the post.</item>
/// <item><c>layout</c> (<see cref="Layout"/>): pinned theme-token changes in one studio view, applied by the Assistant panel through the
/// studio's handle (<c>IStudioHandle.ApplyLayoutAsync</c>: one Undo step, refused when the user may not arrange the post) (A2).</item>
/// <item><c>text</c> (<see cref="Text"/>): composed or rephrased text for one text value of a post or of one of its contents;
/// <c>POST /compose/apply</c> saves it through Content as the editor, at <see cref="BaseVersion"/> (A2).</item>
/// <item><c>analysis</c> (<see cref="Analysis"/>): the studio's problems and warnings of one view, each explained, with a fix when
/// there is one (a layout patch or a text patch) (A2).</item>
/// <item><c>placement</c> (<see cref="Placement"/>): a content to attach to a region (A2/S2).</item>
/// <item><c>keywords</c> (<see cref="Keywords"/>): keyword names the model proposed (candidates), for the editor to choose
/// with the Keywords picker, with the concepts Keywords matched to each (A1-K).</item>
/// <item><c>concepts</c> (<see cref="Concepts"/>): the concepts a post should carry, for Module.Seo's keyword suggestions
/// ("Suggest with AI"); an existing concept, or a new name the editor creates with Keywords' create-concept.</item>
/// <item><c>display</c> (<see cref="Display"/>): a new page format of a post kind, a DynamicFields display tree keyed
/// <c>full-…</c>; Module.Ai's <c>POST /formats/apply</c> saves it as a display draft as the editor (never published).
/// <see cref="PostId"/> is the post it was made for (0: none) and <see cref="BaseVersion"/> 0 (a new display).</item>
/// <item><c>media</c> (<see cref="Media"/>): texts of a file in Module.Media, field by field; Media's Describe dialog puts
/// the ones the editor uses into its form, and the editor saves them with Media's <c>PUT /files/{id}</c>.
/// <see cref="BaseVersion"/> is the file's Media version (0: not described yet), <see cref="PostId"/> the post the file
/// was picked for (0: none).</item>
/// <item><c>seoDefaults</c> (<see cref="SeoDefaults"/>): templates of a post kind's search and sharing defaults;
/// DynamicFields' field builder puts the ones the editor uses into its form, and the editor saves and publishes the field.
/// <see cref="BaseVersion"/> is the kind's field version read, <see cref="PostId"/> 0.</item>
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
    double? Confidence = null,
    ConceptsPatch? Concepts = null,
    DisplayPatch? Display = null,
    MediaPatch? Media = null,
    SeoDefaultsPatch? SeoDefaults = null,
    TextPatch? Text = null,
    AnalysisPatch? Analysis = null);

/// <summary>The targets of <see cref="SuggestionPatch"/>.</summary>
public static class PatchTargets
{
    public const string Values = "values";
    public const string Layout = "layout";
    public const string Placement = "placement";
    public const string Keywords = "keywords";
    public const string Concepts = "concepts";
    public const string Display = "display";
    public const string Media = "media";
    public const string SeoDefaults = "seoDefaults";
    public const string Text = "text";
    public const string Analysis = "analysis";
}

/// <summary>
/// Composed (<see cref="Modes.Compose"/>) or rephrased text for the value <see cref="Key"/> of <see cref="Part"/> (<c>prop:{key}</c>:
/// a root value of the post; <c>content:{id}</c>: a value of one of its contents), in <see cref="Culture"/>. <see cref="Text"/> is
/// already cleaned to what the caller may write (<see cref="Level"/>: <c>none</c>, <c>basic</c> or <c>full</c> rich text rights; plain
/// text has none), and Content checks it again on save. <see cref="Current"/> is the value now, for the diff.
/// </summary>
public sealed record TextPatch(string Part, string Key, string Label, string Mode, string Culture, bool RichText, string Level, string Text,
    string Current, int? MaxLength = null)
{
    public static class Modes
    {
        public const string Compose = "compose";
        public const string Rephrase = "rephrase";
    }
}

/// <summary>
/// The studio's findings in <see cref="View"/> (<c>mobile</c>, <c>tablet</c>, <c>desktop</c>, <c>amp</c>), problems and warnings kept
/// apart by <see cref="AnalysisFinding.Severity"/>.
/// </summary>
public sealed record AnalysisPatch(string View, string Culture, IReadOnlyList<AnalysisFinding> Findings);

/// <summary>
/// One problem or warning (<see cref="Severity"/>: <c>problem</c> blocks publishing, <c>warning</c> does not), as the studio reported
/// it, with the model's <see cref="Explanation"/> (null: it did not explain this one) and a <see cref="Fix"/> when there is one.
/// </summary>
public sealed record AnalysisFinding(string Severity, string Code, string Message, string? PartId, string? Path, string? Explanation,
    FindingFix? Fix);

/// <summary>
/// What the editor can do about a finding: <c>layout</c> (<see cref="Layout"/>: pinned token changes, applied through the studio's
/// handle), <c>text</c> (<see cref="Text"/>: applied through Content), or <c>advice</c> only (<see cref="Advice"/>).
/// </summary>
public sealed record FindingFix(string Kind, LayoutPatch? Layout = null, TextPatch? Text = null, string? Advice = null)
{
    public const string KindLayout = "layout";
    public const string KindText = "text";
    public const string KindAdvice = "advice";
}

/// <summary>
/// Proposed search and sharing templates of post kind <see cref="Kind"/> (read at field version <see cref="KindVersion"/>):
/// one per template that differs from the builder's. <see cref="Culture"/>: the language of the patch's rationale.
/// </summary>
public sealed record SeoDefaultsPatch(string Kind, int KindVersion, string Culture, IReadOnlyList<SeoTemplateProposal> Templates);

/// <summary>
/// One proposed template: <see cref="Template"/> (<c>title</c>, <c>description</c>, <c>shareTitle</c> or
/// <c>shareDescription</c>), the builder's template when asked (<see cref="Current"/>, null: none) and the proposal.
/// </summary>
public sealed record SeoTemplateProposal(string Template, string? Current, string Value);

/// <summary>
/// Proposed texts of file <see cref="FileId"/>, one per field and language, only for the fields that are empty now: a text
/// the editor wrote is never proposed again. <see cref="Culture"/>: the editor's language (the keyword names are in it).
/// </summary>
public sealed record MediaPatch(Guid FileId, string Culture, IReadOnlyList<MediaFieldProposal> Fields);

/// <summary>
/// One proposed text: <see cref="Field"/> (<c>description</c>, <c>altText</c> or <c>caption</c>) in
/// <see cref="Language"/> (<c>ar</c> or <c>en</c>), a field that is empty now. <see cref="Basis"/>: <c>translation</c>
/// (of the same field in the other language) or <c>draft</c> (written from the file's other texts, name, folders and
/// post; the editor checks it).
/// </summary>
public sealed record MediaFieldProposal(string Field, string Language, string Value, string Basis)
{
    public const string Translation = "translation";
    public const string Draft = "draft";
}

/// <summary>
/// A new page format of post kind <see cref="FieldKey"/>: the display <see cref="Key"/> (<c>full-…</c>), its
/// <see cref="Title"/> in English and Arabic and its <see cref="Trees"/> (DynamicFields' display trees:
/// <c>{ "default": node }</c>), checked against field version <see cref="FieldVersion"/>. <see cref="Reasons"/> are in
/// <see cref="Culture"/>, the post's language. <see cref="Valid"/>: the trees passed the checks, SEO roles included; an
/// invalid proposal cannot be applied. <see cref="Examples"/>: the display keys the model was shown, best first.
/// <see cref="Fixes"/>: what the safe fixes changed in the model's answer (and roles added as a last resort).
/// </summary>
public sealed record DisplayPatch(string FieldKey, int FieldVersion, string Key, IReadOnlyDictionary<string, string> Title, JsonElement Trees,
    string Culture, IReadOnlyList<string> Reasons, bool Valid, IReadOnlyList<string> Examples, IReadOnlyList<string> Fixes, string? Device = null);

/// <summary>
/// Proposed values of one value group (<see cref="Group"/>, e.g. <c>seo</c>) of a node (<see cref="NodeId"/>; null: the
/// post's root). <see cref="Set"/> has only the group's keys; <see cref="Current"/> has their values now, for the diff.
/// <see cref="Culture"/>: the language the values are written in. <see cref="Titles"/>: each key's title in the field's
/// schema, to label the values as the field's editor does (a key without a title is left out).
/// </summary>
public sealed record ValuesPatch(string Group, string? NodeId, string FieldKey, int FieldVersion, string Culture, JsonElement Set,
    JsonElement Current, IReadOnlyDictionary<string, string>? Titles = null);

/// <summary>Token changes in one view (<c>mobile</c>, <c>tablet</c>, <c>desktop</c>, <c>amp</c>: the studio contract's view keys).</summary>
public sealed record LayoutPatch(string View, IReadOnlyList<LayoutOp> Ops);

/// <summary>
/// One change: set the style <see cref="Property"/> (<c>width</c>, <c>tone</c>, <c>foreground</c>...) of the studio part
/// <see cref="Target"/> (<c>region:main</c>, <c>content:{id}</c>, <c>prop:headline</c>) to the pinned <see cref="Token"/>. The panel turns
/// each into a <c>StudioLayoutOp.Token</c>; never a raw value, a hex color or CSS.
/// </summary>
public sealed record LayoutOp(string Target, string Property, string Token);

/// <summary>Attach <see cref="ContentId"/> to the region <see cref="RegionId"/>.</summary>
public sealed record PlacementPatch(string RegionId, Guid ContentId);

/// <summary>
/// Keyword names the model proposed (<see cref="Candidates"/>), each with the concepts Keywords found for it. The model
/// never chooses a concept, and neither does the server: <see cref="ConceptIds"/> stays empty, and the editor chooses in
/// DynamicFields' form (the Keywords picker gets the names as suggestions). <see cref="Fields"/>: the post's Keyword values
/// the names are for. <see cref="Matched"/>: false when Keywords could not be asked (not installed, not reachable, or the
/// caller lacks <c>keywords.read</c>); the names are then hints only.
/// </summary>
public sealed record KeywordsPatch(IReadOnlyList<int> ConceptIds, IReadOnlyList<KeywordCandidate> Candidates,
    IReadOnlyList<KeywordValue>? Fields = null, bool Matched = false);

/// <summary>
/// A name the model proposed, in <see cref="Culture"/>, and the concepts like it (best first, at most five).
/// <see cref="Exact"/>: the best one has that very name (Keywords' folding: case, accents, Arabic letter forms, ta marbuta
/// and a leading ال ignored); only an exact match may start out ticked in the panel.
/// </summary>
public sealed record KeywordCandidate(string Label, string Culture, IReadOnlyList<ConceptMatch>? Matches = null, bool Exact = false);

/// <summary>A concept Keywords matched to a name: its id (what a Keyword value holds), name in the post's language, type, slug, score.</summary>
public sealed record ConceptMatch(int Id, string Name, string? Type, string? Slug, double Score);

/// <summary>A Keyword value of the group (<see cref="Key"/>), holding a list of concept ids or one (<see cref="Multiple"/>).</summary>
public sealed record KeywordValue(string Key, bool Multiple);

/// <summary>
/// The concepts the model proposes for a post (<see cref="Culture"/>: the language the names are in), best first.
/// <see cref="Matched"/>: false when Keywords could not be asked; every suggestion is then a new name.
/// </summary>
public sealed record ConceptsPatch(string Culture, IReadOnlyList<ConceptSuggestion> Suggestions, bool Matched, int RelatedPosts = 0);

/// <summary>
/// One proposed concept. <see cref="ConceptId"/> is set only when Keywords has a concept of that very name
/// (<see cref="KeywordCandidate.Exact"/>); otherwise it is a new name, with the model's guess of its schema.org
/// <see cref="Type"/>, and <see cref="Similar"/> lists the concepts like it (the create-concept dialog shows them too).
/// <see cref="Score"/>: from 0 to 1. <see cref="Fit"/>: <c>about</c>, <c>mentions</c> or <c>keywords</c>.
/// <see cref="Reason"/>: the model's words, in the post's language.
/// <see cref="Votes"/>: how many of the <see cref="ConceptsPatch.RelatedPosts"/> similar published posts carry this concept
/// (A3: Search's similarity votes rank and confirm; they never choose). <see cref="Basis"/>: <c>name</c> (the model named it,
/// Keywords has it), <c>name+votes</c> (and similar posts carry it too), <c>votes</c> (only similar posts carry it: the model
/// did not name it), <c>new</c> (a name no concept has yet).
/// </summary>
public sealed record ConceptSuggestion(string Name, string? ConceptId, string? Type, string Fit, double Score, string? Reason,
    IReadOnlyList<ConceptMatch>? Similar = null, int Votes = 0, string Basis = SuggestionBases.Name);

public static class SuggestionBases
{
    public const string Name = "name";
    public const string NameAndVotes = "name+votes";
    public const string Votes = "votes";
    public const string New = "new";
}

/// <summary>A problem found in a suggestion (a validation issue that remained) or with the request (no seo values).</summary>
public sealed record AiIssue(string Code, string Message, string? Path = null);
