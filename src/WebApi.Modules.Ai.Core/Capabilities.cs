namespace soft.square.net.WebApi.Modules.Ai.Core;

/// <summary>
/// The things the assistant can do, one key each. A tenant's <see cref="SettingsAggregate.CapabilityPolicy"/> says how
/// each one is served; a capability without a policy is served locally (<see cref="RoutingMode.Local"/>).
/// </summary>
public static class Capabilities
{
    /// <summary>Proposed values for a post's <c>seo</c> value group.</summary>
    public const string Seo = "seo";

    /// <summary>New or rewritten copy for a block (A2).</summary>
    public const string Compose = "compose";

    /// <summary>A review of the studio's views: readability, missing fields, AMP risks (A2).</summary>
    public const string Analyze = "analyze";

    /// <summary>
    /// Keyword concepts for a post: "Suggest with AI" in Module.Seo's keyword suggestions (the <c>ai</c> keyword
    /// suggester). Off: no suggestions and no model call.
    /// </summary>
    public const string Keywords = "keywords";

    /// <summary>
    /// A new page format of a post kind (the Personalized Formatter's "Create"): a DynamicFields display tree keyed
    /// <c>full-…</c>, proposed for the editor, saved as a display draft only when the editor applies it. Off: no model call.
    /// </summary>
    public const string Format = "format";

    /// <summary>
    /// Proposed texts and keywords of one file in Module.Media ("Suggest with AI" in its Describe dialog): a description,
    /// alt text and caption in Arabic and English, translated from the other language or drafted from what is known about
    /// the file, and keyword names matched in Keywords. Nothing is saved until the editor applies it. Off: no model call.
    /// </summary>
    public const string Media = "media";

    /// <summary>
    /// Better search and sharing templates of a post kind ("Suggest with AI" in DynamicFields' field builder): the
    /// default title, description, share title and share description, with DynamicFields' tokens only. Nothing is saved
    /// until the editor uses them in the builder and publishes the field. Off: no model call.
    /// </summary>
    public const string SeoDefaults = "seo-defaults";

    public static IReadOnlyList<string> All { get; } = [Seo, Compose, Analyze, Keywords, Format, Media, SeoDefaults];

    /// <summary>Capabilities whose answer is JSON against a schema (they use a provider's structured model).</summary>
    public static bool IsStructured(string capability) => capability is Seo or Analyze or Keywords or Format or Media or SeoDefaults;

    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}

/// <summary>How a capability is served for a tenant.</summary>
public enum RoutingMode
{
    /// <summary>Only a local model (Ollama). The default.</summary>
    Local = 0,

    /// <summary>A local model; an external provider only when the local answer fails validation after a retry.</summary>
    LocalThenExternal = 1,

    /// <summary>An external provider (never while the tenant's local-only lock is on).</summary>
    External = 2,

    /// <summary>The capability is turned off for the tenant.</summary>
    Off = 3
}
