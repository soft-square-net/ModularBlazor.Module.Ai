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
/// edited, newest first), then display <b>drafts</b>. A display that cannot be read, or whose trees are too large for a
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
