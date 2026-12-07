using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.UseCases.Safety;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Training;

/// <summary>What goes into a dataset: the consent level it is for and the filters (all optional but the level).</summary>
public sealed record DatasetFilters(TrainingConsent Level, IReadOnlyList<string>? Cultures = null, string? PostKind = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null, IReadOnlyList<string>? Dispositions = null, bool IncludeExternal = false);

/// <summary>Why records were left out, counted once each (the first reason that applies).</summary>
/// <param name="PostGone">The post the suggestion was for was deleted, or the exporting admin may not read it.</param>
public sealed record ExclusionCounts(int Expired, int NoConsent, int External, int Disposition, int Filtered, int Sensitive, int Duplicate, int OverLimit,
    int PostGone = 0);

/// <summary>What input each pair carries: the post's whole text, or the 600-character summary and why.</summary>
/// <param name="FullText">The post read again, its hash still the one the model saw: the title and the texts.</param>
/// <param name="Changed">The post changed since: its text is not what the model saw, so the summary is kept.</param>
/// <param name="NoPost">An older record (before the post id was kept), or a suggestion that was not for a post.</param>
/// <param name="SensitiveText">The whole text has something <see cref="Redaction"/> would change (the summary had not): the summary is kept.</param>
/// <param name="OverBudget">The dataset reached <c>Ai:Training:MaxDatasetChars</c>: the remaining pairs keep the summary.</param>
public sealed record InputCounts(int FullText, int Changed, int NoPost, int SensitiveText, int OverBudget);

/// <summary>The made export: the JSONL, its hash, the pairs' count and the manifest (JSON).</summary>
public sealed record DatasetExport(string Content, string ContentHash, int RecordCount, string Manifest, ExclusionCounts Excluded, InputCounts Inputs);

/// <summary>The records that passed the rules, newest first, and why the others were left out.</summary>
public sealed record DatasetSelection(IReadOnlyList<AiFeedback> Kept, ExclusionCounts Excluded, IReadOnlySet<string> Dispositions,
    IReadOnlySet<string>? Cultures, int MaxPairs);

/// <summary>A post as the export read it again: null when it is gone or may not be read.</summary>
public sealed record ExportPost(string Title, IReadOnlyList<string> Texts, string InputHash);

/// <summary>
/// Turns a tenant's feedback records into a training dataset (A6), in two steps around reading the posts again:
/// <see cref="Select"/> applies the rules below, then <see cref="Write"/> writes the pairs. The rules, in this order, each record
/// counted once under the first that excludes it:
/// <list type="number">
/// <item><b>expired</b>: past its retention date;</item>
/// <item><b>noConsent</b>: its consent <i>snapshot</i> (what the tenant allowed when the editor decided, never the current setting)
/// is below the dataset's level. Contribute implies own-adapter; none implies neither;</item>
/// <item><b>external</b>: the draft came from an external provider (unless asked for);</item>
/// <item><b>disposition</b>: accepted and edited are kept by default; rejected has no final values;</item>
/// <item><b>filtered</b>: not in the culture, post kind or dates asked for;</item>
/// <item><b>sensitive</b>: <see cref="Redaction"/> would change any of its text (an e-mail, a number, a key...): such a record
/// is left out whole, never partly redacted, so a pair is either clean or absent;</item>
/// <item><b>duplicate</b>: the same input (hash and culture) was decided more than once: the newest wins;</item>
/// <item><b>overLimit</b>: beyond the newest <c>MaxPairs</c>;</item>
/// <item><b>postGone</b>: the post was deleted, or the exporting admin may not read it.</item>
/// </list>
/// <para>The input of a pair is the post's whole text (its title and texts, cleaned and cut the way the SEO prompt cuts them) when
/// the post read again still has the hash the model saw, is clean, and the dataset has room (<see cref="InputCounts"/>);
/// otherwise the 600-character summary the record keeps.</para>
/// A line holds only the culture, the post kind, the input (summary, and title and texts when whole), the final values, the draft
/// when the editor changed it and the disposition. No user, job, post or tenant id, no time. The pairs are ordered by the input
/// hash, so equal data makes equal bytes.
/// </summary>
public static class DatasetExporter
{
    public const string Format = "modularblazor.ai.dataset/2";

    public static DatasetSelection Select(IEnumerable<AiFeedback> records, DatasetFilters filters, int maxPairs, DateTimeOffset now)
    {
        var dispositions = filters.Dispositions is { Count: > 0 } d ? d.ToHashSet(StringComparer.Ordinal)
            : [FeedbackDispositions.Accepted, FeedbackDispositions.Edited];
        var cultures = filters.Cultures is { Count: > 0 } c ? c.Select(x => x.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal) : null;
        int expired = 0, noConsent = 0, external = 0, disposition = 0, filtered = 0, sensitive = 0, duplicate = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var chosen = new List<AiFeedback>();

        foreach (var r in records.OrderByDescending(r => r.CapturedAt).ThenByDescending(r => r.Id))
        {
            if (r.ExpiresAt is { } end && end <= now) { expired++; continue; }
            if (r.ConsentAtCapture < filters.Level) { noConsent++; continue; }
            if (r.External && !filters.IncludeExternal) { external++; continue; }
            if (!dispositions.Contains(r.Disposition) || !FeedbackDispositions.IsKept(r.Disposition) || r.Final is null) { disposition++; continue; }
            if ((cultures is not null && !cultures.Contains(r.Culture.ToLowerInvariant())) ||
                (filters.PostKind is not null && r.PostKind != filters.PostKind) ||
                (filters.From is { } from && r.CapturedAt < from) || (filters.To is { } to && r.CapturedAt >= to)) { filtered++; continue; }
            if (IsSensitive(r)) { sensitive++; continue; }
            if (!seen.Add($"{r.Culture}|{r.InputHash}")) { duplicate++; continue; }
            chosen.Add(r);
        }

        var kept = chosen.Take(maxPairs).ToList();
        return new DatasetSelection(kept, new ExclusionCounts(expired, noConsent, external, disposition, filtered, sensitive, duplicate,
            Math.Max(0, chosen.Count - kept.Count)), dispositions, cultures, maxPairs);
    }

    /// <summary>
    /// Writes the selected pairs. <paramref name="posts"/> holds the posts read again by id (a missing key: not read; a null value:
    /// gone or not readable). <paramref name="maxContextChars"/> is the SEO prompt's budget; <paramref name="maxDatasetChars"/>
    /// the most text one dataset holds (0: no limit).
    /// </summary>
    public static DatasetExport Write(string capability, int version, DatasetSelection selection, DatasetFilters filters,
        IReadOnlyDictionary<int, ExportPost?> posts, int maxContextChars, long maxDatasetChars, DateTimeOffset now)
    {
        int gone = 0, full = 0, changed = 0, noPost = 0, sensitiveText = 0, overBudget = 0;
        long size = 0;
        var lines = new List<(AiFeedback Record, string Line)>();

        foreach (var r in selection.Kept)
        {
            Whole? whole = null;
            if (r.PostId is not { } postId || !posts.TryGetValue(postId, out var post)) noPost++;
            else if (post is null) { gone++; continue; }
            else if (!string.Equals(post.InputHash, r.InputHash, StringComparison.OrdinalIgnoreCase)) changed++;
            else
            {
                var candidate = Cut(post, maxContextChars);
                var length = candidate.Title.Length + candidate.Texts.Sum(t => t.Length);
                if (Changes(candidate.Title) || candidate.Texts.Any(Changes)) sensitiveText++;
                else if (maxDatasetChars > 0 && size + length > maxDatasetChars) overBudget++;
                else { whole = candidate; full++; }
            }

            var line = Line(r, whole);
            size += line.Length;
            lines.Add((r, line));
        }

        lines = [.. lines.OrderBy(l => l.Record.InputHash, StringComparer.Ordinal).ThenBy(l => l.Record.Culture, StringComparer.Ordinal)];
        var content = new StringBuilder();
        foreach (var (_, line) in lines) content.Append(line).Append('\n');
        var text = content.ToString();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var excluded = selection.Excluded with { PostGone = gone };
        var inputs = new InputCounts(full, changed, noPost, sensitiveText, overBudget);
        var kept = lines.Select(l => l.Record).ToList();

        var manifest = JsonSerializer.Serialize(new
        {
            format = Format,
            capability,
            version,
            consentLevel = filters.Level == TrainingConsent.Contribute ? "contribute" : "own-adapter",
            createdAt = now,
            filters = new
            {
                cultures = selection.Cultures?.Order().ToArray(), postKind = filters.PostKind, from = filters.From, to = filters.To,
                dispositions = selection.Dispositions.Order().ToArray(), includeExternal = filters.IncludeExternal, maxPairs = selection.MaxPairs,
                maxContextChars, maxDatasetChars
            },
            records = kept.Count,
            perCulture = kept.GroupBy(r => r.Culture).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            perDisposition = kept.GroupBy(r => r.Disposition).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            inputs,
            excluded,
            line = new
            {
                culture = "string", postKind = "string?",
                input = "the title and the start of the input (at most 600 characters)",
                title = "the post's title, when the whole text is included",
                texts = "the post's texts, cleaned and cut as the SEO prompt cuts them, when the whole text is included",
                output = "the values the editor kept (JSON)", draft = "what the assistant proposed, only when the editor changed it",
                disposition = "accepted | edited"
            },
            contentHash = hash
        }, JsonSerializerOptions.Web);
        return new DatasetExport(text, hash, kept.Count, manifest, excluded, inputs);
    }

    /// <summary>A post's title and texts, cleaned and cut exactly as <see cref="SeoPrompt.Build"/> puts them in the prompt.</summary>
    private static Whole Cut(ExportPost post, int maxContextChars)
    {
        var title = SeoPrompt.Clean(post.Title);
        var used = "Title: ".Length + title.Length + Environment.NewLine.Length;
        var budget = Math.Max(500, maxContextChars);
        var texts = new List<string>();
        foreach (var part in post.Texts.Select(SeoPrompt.Clean).Where(t => t.Length > 0))
        {
            if (used >= budget) break;
            var room = budget - used;
            var kept = part.Length <= room ? part : part[..room] + " …";
            texts.Add(kept);
            used += kept.Length + Environment.NewLine.Length;
        }

        return new Whole(title, texts);
    }

    private sealed record Whole(string Title, IReadOnlyList<string> Texts);

    private static bool IsSensitive(AiFeedback r) =>
        Changes(r.InputSummary) || Changes(r.Draft) || Changes(r.Final);

    private static bool Changes(string? text) => text is not null && Redaction.Redact(text) != text;

    private static string Line(AiFeedback r, Whole? whole)
    {
        using var output = JsonDocument.Parse(r.Final!);
        var edited = r.Disposition == FeedbackDispositions.Edited;
        using var draft = edited ? JsonDocument.Parse(r.Draft) : null;
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["culture"] = r.Culture,
            ["postKind"] = r.PostKind,
            ["input"] = r.InputSummary,
            ["title"] = whole?.Title,
            ["texts"] = whole?.Texts,
            ["output"] = output.RootElement.Clone(),
            ["draft"] = draft?.RootElement.Clone(),
            ["disposition"] = r.Disposition
        }.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value), JsonSerializerOptions.Web);
    }

    /// <summary>A post read again for the export, with the hash the SEO capability computes (<see cref="FeedbackShape.InputHash"/>).</summary>
    public static ExportPost ToExport(PostForAi post) => new(post.Title, post.Texts, FeedbackShape.InputHash(post));
}
