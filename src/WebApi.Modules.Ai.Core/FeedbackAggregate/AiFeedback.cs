using Ardalis.Specification;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;

namespace soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;

/// <summary>What an editor did with a suggestion.</summary>
public static class FeedbackDispositions
{
    /// <summary>Applied as the assistant wrote it.</summary>
    public const string Accepted = "accepted";

    /// <summary>Applied after the editor changed it.</summary>
    public const string Edited = "edited";

    /// <summary>Dismissed.</summary>
    public const string Rejected = "rejected";

    public static bool IsKnown(string? value) => value is Accepted or Edited or Rejected;

    /// <summary>Dispositions that make a usable example (the editor kept something).</summary>
    public static bool IsKept(string value) => value is Accepted or Edited;
}

/// <summary>
/// What an editor decided about one suggestion, in the shape the learning loop needs (A4): the task, a bounded summary of the
/// input, the draft the assistant proposed, what the editor finally kept, the disposition, and the tenant's consent at the
/// moment of capture. Used for few-shot examples inside the tenant; used for training only where
/// <see cref="ConsentAtCapture"/> allows it (A6 reads the snapshot, never the tenant's current setting).
/// <para>The input is a short summary (the title and the start of the text, at most <see cref="InputMaxLength"/> characters) and a
/// hash of the whole input; the full text is never stored. Records expire (<see cref="ExpiresAt"/>, from
/// <c>Ai:FeedbackRetentionDays</c>) and are purged.</para>
/// </summary>
public sealed class AiFeedback : AggregateRoot<long>, ITenantOwned
{
    public const int IdLength = 32;
    public const int UserIdLength = 128;
    public const int KindLength = 128;
    public const int CultureLength = 16;
    public const int InputMaxLength = 600;
    public const int ValuesMaxLength = 8000;
    public const int ServedByLength = 160;
    public const int HashLength = 64;

    private AiFeedback() { } // EF Core

    public string TenantId { get; set; } = "";

    /// <summary>The job that made the suggestion, and the suggestion's id: one record per suggestion.</summary>
    public string JobId { get; private set; } = "";
    public string PatchId { get; private set; } = "";
    public string UserId { get; private set; } = "";

    /// <summary>The capability (<see cref="Capabilities"/>) and the patch target (<c>values</c>, <c>text</c>, ...).</summary>
    public string Capability { get; private set; } = "";
    public string Target { get; private set; } = "";

    /// <summary>The kind of post (its root field key), when the suggestion was for one.</summary>
    public string? PostKind { get; private set; }

    /// <summary>
    /// The post the suggestion was for, when it was for one. A dataset export reads the post's whole text again by this id, and uses it
    /// only while its hash is still <see cref="InputHash"/> (the text the model saw); the text itself is never stored here.
    /// </summary>
    public int? PostId { get; private set; }

    public string Culture { get; private set; } = "";

    /// <summary>SHA-256 (hex) of the whole input the model saw, to find repeats without keeping the text.</summary>
    public string InputHash { get; private set; } = "";

    /// <summary>The title and the start of the input, cut to <see cref="InputMaxLength"/>: what the few-shot example shows as the input.</summary>
    public string InputSummary { get; private set; } = "";

    /// <summary>What the assistant proposed, as JSON.</summary>
    public string Draft { get; private set; } = "";

    /// <summary>What the editor kept, as JSON; null when rejected.</summary>
    public string? Final { get; private set; }

    public string Disposition { get; private set; } = "";

    /// <summary>What served the suggestion, e.g. <c>ollama:qwen3:8b</c> or <c>openai:gpt-4.1</c>.</summary>
    public string ServedBy { get; private set; } = "";

    /// <summary>The suggestion came from an external provider (the teacher): training tools may treat such pairs differently.</summary>
    public bool External { get; private set; }

    /// <summary>The tenant's training consent when the feedback was captured.</summary>
    public TrainingConsent ConsentAtCapture { get; private set; }

    public DateTimeOffset CapturedAt { get; private set; }

    /// <summary>After this the record is purged and no longer used; null: kept until the tenant deletes it.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    public static AiFeedback Capture(string jobId, string patchId, string userId, string capability, string target, string? postKind,
        string culture, string inputHash, string inputSummary, string draft, string? final, string disposition, string servedBy,
        bool external, TrainingConsent consent, DateTimeOffset now, int retentionDays, int? postId = null)
    {
        if (!FeedbackDispositions.IsKnown(disposition)) throw new DomainException($"Unknown disposition '{disposition}'.");
        if (disposition == FeedbackDispositions.Rejected ? final is not null : final is null)
            throw new DomainException("A rejected suggestion has no final values; an accepted or edited one has.");
        if (draft.Length > ValuesMaxLength || (final?.Length ?? 0) > ValuesMaxLength)
            throw new DomainException($"A suggestion's values are kept up to {ValuesMaxLength} characters.");
        return new AiFeedback
        {
            JobId = Cut(jobId, IdLength), PatchId = Cut(patchId, IdLength), UserId = Cut(userId, UserIdLength),
            Capability = Cut(capability, CapabilityPolicy.CapabilityMaxLength), Target = Cut(target, CapabilityPolicy.CapabilityMaxLength),
            PostKind = postKind is null ? null : Cut(postKind, KindLength), PostId = postId, Culture = Cut(culture, CultureLength),
            InputHash = Cut(inputHash, HashLength), InputSummary = Cut(inputSummary, InputMaxLength),
            Draft = draft, Final = final, Disposition = disposition, ServedBy = Cut(servedBy, ServedByLength), External = external,
            ConsentAtCapture = consent, CapturedAt = now, ExpiresAt = retentionDays > 0 ? now.AddDays(retentionDays) : null
        };
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>Records of one capability and culture that an editor kept, newest first (the few-shot candidates).</summary>
public sealed class KeptFeedbackSpec : Specification<AiFeedback>
{
    public KeptFeedbackSpec(string capability, string target, string culture, string? postKind, DateTimeOffset now, int take)
    {
        Query.Where(f => f.Capability == capability && f.Target == target && f.Culture == culture
                         && (f.Disposition == FeedbackDispositions.Accepted || f.Disposition == FeedbackDispositions.Edited)
                         && (f.ExpiresAt == null || f.ExpiresAt > now));
        if (postKind is not null) Query.Where(f => f.PostKind == postKind);
        Query.OrderByDescending(f => f.CapturedAt).Take(take);
    }
}

/// <summary>The record of one suggestion, if the editor already decided on it.</summary>
public sealed class FeedbackOfPatchSpec : Specification<AiFeedback>
{
    public FeedbackOfPatchSpec(string jobId, string patchId) => Query.Where(f => f.JobId == jobId && f.PatchId == patchId);
}

/// <summary>Records past their expiry (purged), or all of the tenant's when <paramref name="now"/> is null.</summary>
public sealed class ExpiredFeedbackSpec : Specification<AiFeedback>
{
    public ExpiredFeedbackSpec(DateTimeOffset? now)
    {
        if (now is { } at) Query.Where(f => f.ExpiresAt != null && f.ExpiresAt <= at);
    }
}

/// <summary>All of a capability's records, for a dataset export (A6, which filters them further in memory).</summary>
public sealed class FeedbackForExportSpec : Specification<AiFeedback>
{
    public FeedbackForExportSpec(string capability) => Query.Where(f => f.Capability == capability);
}
