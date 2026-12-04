using System.Text.Json.Nodes;
using soft.square.net.WebApi.Modules.Ai.Core.FormatAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Formats;

/// <summary>Where an example came from.</summary>
public static class ExampleSources
{
    /// <summary>A published page display of the tenant's.</summary>
    public const string Published = "published";

    /// <summary>A format the assistant created that an editor saved (accepted or edited).</summary>
    public const string Kept = "kept";

    /// <summary>A display draft of the tenant's, never published.</summary>
    public const string Draft = "draft";

    /// <summary>The kind's starter page (<see cref="StarterExample"/>), when the tenant has no page display of it yet.</summary>
    public const string Starter = "starter";
}

/// <summary>
/// A kind's Standard page in the arrangement of DynamicFields' starter <c>full</c> displays, built from the kind itself:
/// the section (when it has one), the title as a heading, the summary, a row with the byline and the dates, the lead
/// image, the body, the keywords. The values are found by their SEO role (any title, lead-image, byline and date
/// carrier), so a tenant's own kinds get one too. It passes the page rules: every role is shown.
/// </summary>
public static class StarterExample
{
    /// <summary>The example's key: never a display of the tenant's (no <c>full</c> prefix), so the model cannot reuse it.</summary>
    public const string Key = "starter";

    public static IReadOnlyDictionary<string, string> Title { get; } = new Dictionary<string, string> { ["en"] = "Starter page", ["ar"] = "الصفحة المبدئية" };

    public static JsonObject For(KindShape kind)
    {
        var roles = DisplayModel.RolesOf(kind).ToDictionary(r => r.Role.Name, r => r.Carriers);
        string? Carrier(string role) => roles.TryGetValue(role, out var c) ? kind.Properties.First(p => c.Contains(p.Key)).Key : null;
        string As(string key, string? preferred = null) =>
            DisplayModel.AsFor.GetValueOrDefault(kind.Property(key)!.Kind) is { } allowed
                ? preferred is not null && allowed.Contains(preferred) ? preferred : allowed[0]
                : "text";
        JsonObject V(string id, string key, string shownAs, JsonObject? tokens = null, bool ifHas = false)
        {
            var node = new JsonObject { ["id"] = id, ["kind"] = DisplayModel.Value, ["property"] = key, ["as"] = shownAs };
            if (tokens is not null) node["tokens"] = tokens;
            if (ifHas) node["if"] = new JsonObject { ["has-value"] = key };
            return node;
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var page = new JsonArray();
        if (kind.Property("section") is { } section && used.Add(section.Key))
            page.Add(V("section", section.Key, As(section.Key, "chips"), new JsonObject { ["tone"] = "accent", ["size"] = "sm" }, ifHas: true));
        if (Carrier("title") is { } title && used.Add(title))
            page.Add(V("title", title, As(title, "heading"), new JsonObject { ["size"] = "xl" }));
        if (kind.Shown.FirstOrDefault(p => p.SchemaProperty == "description" && !used.Contains(p.Key)) is { } summary && used.Add(summary.Key))
            page.Add(V("summary", summary.Key, As(summary.Key), new JsonObject { ["size"] = "lg", ["tone"] = "muted" }));
        var meta = new JsonArray();
        if (Carrier("byline") is { } byline && used.Add(byline)) meta.Add(V("byline", byline, As(byline)));
        if (roles.TryGetValue("date", out var dates))
            foreach (var date in kind.Properties.Where(p => dates.Contains(p.Key)).Select(p => p.Key).Where(used.Add))
                meta.Add(V(date, date, As(date), ifHas: meta.Count > 1));
        if (meta.Count > 0)
            page.Add(new JsonObject { ["id"] = "meta", ["kind"] = DisplayModel.Row, ["tokens"] = new JsonObject { ["spacing"] = "sm", ["tone"] = "muted", ["size"] = "sm" }, ["children"] = meta });
        if (Carrier("lead image") is { } lead && used.Add(lead))
            page.Add(V("lead", lead, As(lead, "image"), new JsonObject { ["width"] = "wide" }));
        if (kind.Children.Count > 0) page.Add(new JsonObject { ["id"] = "body", ["kind"] = DisplayModel.Children });
        if (kind.Property("keywords") is { } keywords && kind.Shown.Contains(keywords) && used.Add(keywords.Key))
            page.Add(V("keywords", keywords.Key, As(keywords.Key, "tags"), ifHas: true));
        return new JsonObject { ["default"] = new JsonObject { ["id"] = "page", ["kind"] = DisplayModel.Stack, ["tokens"] = new JsonObject { ["spacing"] = "md" }, ["children"] = page } };
    }
}

/// <summary>A page display of the kind given to the model as an example: its key, title, trees and where it came from.</summary>
public sealed record FormatExample(string Key, IReadOnlyDictionary<string, string> Title, JsonObject Trees, string Source);

/// <summary>What a format is being created for: the kind, the post's features (when a post is given), language and device.</summary>
public sealed record FormatContext(KindShape Kind, PostFeatures? Features, string Culture, string? Device);

/// <summary>
/// The few-shot examples of a format job: the tenant's best page displays of the kind (<c>full</c>, <c>full-…</c>),
/// best first. The seam where the training loop (F4) puts its ranking by reader outcomes; until then
/// <see cref="TenantFormatExamples"/> ranks by status.
/// </summary>
public interface IFormatExamples
{
    Task<IReadOnlyList<FormatExample>> FindAsync(FormatContext context, int take, CallerCredentials caller, CancellationToken ct);
}

/// <summary>
/// Examples by status, as the caller: the tenant's <b>published</b> page displays of the kind first (<c>full</c> before
/// the others, then the most recently changed), then formats the assistant created that editors <b>kept</b> (accepted or
/// edited, newest first), then display <b>drafts</b>; with none of these, the kind's <see cref="StarterExample"/>. A display that cannot be read, or whose trees are too large for a
/// prompt (<see cref="MaxTreeChars"/>), is skipped.
/// </summary>
public sealed class TenantFormatExamples(IDisplayCatalog displays, IReadRepository<FormatProposal> proposals) : IFormatExamples
{
    /// <summary>The largest example trees (JSON characters) put into a prompt.</summary>
    public const int MaxTreeChars = 6000;

    public async Task<IReadOnlyList<FormatExample>> FindAsync(FormatContext context, int take, CallerCredentials caller, CancellationToken ct)
    {
        var kind = context.Kind.Key;
        var pages = (await displays.ListAsync(kind, caller, ct)).Where(d => DisplayModel.IsPageKey(d.Key)).ToList();
        var result = new List<FormatExample>();

        async Task AddAsync(DisplaySummary summary, bool draft, string source)
        {
            if (result.Count >= take || result.Any(r => r.Key == summary.Key)) return;
            try
            {
                if (await displays.GetAsync(kind, summary.Key, draft, caller, ct) is { } trees && Fits(trees.Trees))
                    result.Add(new FormatExample(summary.Key, trees.Title, trees.Trees, source));
            }
            catch (ModuleUnavailableException)
            {
                // One display that cannot be read is not a reason to fail the job.
            }
        }

        foreach (var d in pages.Where(d => d.LatestRevision > 0).OrderBy(d => d.Key == DisplayModel.StandardKey ? 0 : 1).ThenByDescending(d => d.UpdatedAt))
            await AddAsync(d, draft: false, ExampleSources.Published);

        if (result.Count < take)
            foreach (var kept in await proposals.ListAsync(new KeptFormatProposalsSpec(kind, take), ct))
            {
                if (result.Count >= take) break;
                if (result.Any(r => r.Key == kept.DisplayKey) || kept.SavedTrees is null) continue;
                if (JsonNode.Parse(kept.SavedTrees) is JsonObject trees && Fits(trees))
                    result.Add(new FormatExample(kept.DisplayKey, Titles(kept.Title), trees, ExampleSources.Kept));
            }

        foreach (var d in pages.Where(d => d.LatestRevision == 0).OrderByDescending(d => d.UpdatedAt))
            await AddAsync(d, draft: true, ExampleSources.Draft);

        // A tenant with no page display of the kind yet: the kind's starter page, so the model still sees a valid one.
        if (result.Count == 0 && take > 0)
            result.Add(new FormatExample(StarterExample.Key, StarterExample.Title, StarterExample.For(context.Kind), ExampleSources.Starter));

        return result;
    }

    private static bool Fits(JsonObject trees) => trees.ToJsonString().Length <= MaxTreeChars;

    private static IReadOnlyDictionary<string, string> Titles(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject o
                ? o.Where(p => p.Value is JsonValue).ToDictionary(p => p.Key, p => p.Value!.GetValue<string>())
                : new Dictionary<string, string>();
        }
        catch (System.Text.Json.JsonException)
        {
            return new Dictionary<string, string>();
        }
    }
}
