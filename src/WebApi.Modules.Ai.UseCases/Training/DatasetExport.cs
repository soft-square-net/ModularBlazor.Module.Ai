using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Safety;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Training;

/// <summary>What goes into a dataset: the consent level it is for and the filters (all optional but the level).</summary>
public sealed record DatasetFilters(TrainingConsent Level, IReadOnlyList<string>? Cultures = null, string? PostKind = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null, IReadOnlyList<string>? Dispositions = null, bool IncludeExternal = false);

/// <summary>Why records were left out, counted once each (the first reason that applies).</summary>
public sealed record ExclusionCounts(int Expired, int NoConsent, int External, int Disposition, int Filtered, int Sensitive, int Duplicate, int OverLimit);

/// <summary>The made export: the JSONL, its hash, the pairs' count and the manifest (JSON).</summary>
public sealed record DatasetExport(string Content, string ContentHash, int RecordCount, string Manifest, ExclusionCounts Excluded);

/// <summary>
/// Turns a tenant's feedback records into a training dataset, without touching the database (A6). The rules, in this order,
/// each record counted once under the first that excludes it:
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
/// <item><b>overLimit</b>: beyond the newest <c>MaxPairs</c>.</item>
/// </list>
/// A line holds only the culture, the post kind, the input summary, the final values, the draft when the editor changed it and the
/// disposition. No user, job or tenant id, no time. The pairs are ordered by the input hash, so equal data makes equal bytes.
/// </summary>
public static class DatasetExporter
{
    public const string Format = "modularblazor.ai.dataset/1";

    public static DatasetExport Build(string capability, int version, IEnumerable<AiFeedback> records, DatasetFilters filters, int maxPairs,
        DateTimeOffset now)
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

        // The newest MaxPairs, then a stable order (equal data, equal bytes).
        var kept = chosen.Take(maxPairs).OrderBy(r => r.InputHash, StringComparer.Ordinal).ThenBy(r => r.Culture, StringComparer.Ordinal).ToList();
        var content = new StringBuilder();
        foreach (var r in kept) content.Append(Line(r)).Append('\n');
        var text = content.ToString();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var excluded = new ExclusionCounts(expired, noConsent, external, disposition, filtered, sensitive, duplicate, Math.Max(0, chosen.Count - kept.Count));

        var manifest = JsonSerializer.Serialize(new
        {
            format = Format,
            capability,
            version,
            consentLevel = filters.Level == TrainingConsent.Contribute ? "contribute" : "own-adapter",
            createdAt = now,
            filters = new
            {
                cultures = cultures?.Order().ToArray(), postKind = filters.PostKind, from = filters.From, to = filters.To,
                dispositions = dispositions.Order().ToArray(), includeExternal = filters.IncludeExternal, maxPairs
            },
            records = kept.Count,
            perCulture = kept.GroupBy(r => r.Culture).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            perDisposition = kept.GroupBy(r => r.Disposition).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            excluded,
            line = new { culture = "string", postKind = "string?", input = "the title and the start of the input (at most 600 characters), not the whole text", output = "the values the editor kept (JSON)", draft = "what the assistant proposed, only when the editor changed it", disposition = "accepted | edited" },
            contentHash = hash
        }, JsonSerializerOptions.Web);
        return new DatasetExport(text, hash, kept.Count, manifest, excluded);
    }

    private static bool IsSensitive(AiFeedback r) =>
        Changes(r.InputSummary) || Changes(r.Draft) || Changes(r.Final);

    private static bool Changes(string? text) => text is not null && Redaction.Redact(text) != text;

    private static string Line(AiFeedback r)
    {
        using var output = JsonDocument.Parse(r.Final!);
        var edited = r.Disposition == FeedbackDispositions.Edited;
        using var draft = edited ? JsonDocument.Parse(r.Draft) : null;
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["culture"] = r.Culture,
            ["postKind"] = r.PostKind,
            ["input"] = r.InputSummary,
            ["output"] = output.RootElement.Clone(),
            ["draft"] = draft?.RootElement.Clone(),
            ["disposition"] = r.Disposition
        }.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value), JsonSerializerOptions.Web);
    }
}
