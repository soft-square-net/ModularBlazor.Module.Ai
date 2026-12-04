namespace soft.square.net.WebApi.Modules.Ai.Core.FormatAggregate;

/// <summary>What the editor did with a created format.</summary>
public static class FormatDispositions
{
    /// <summary>Proposed, not decided yet.</summary>
    public const string Proposed = "proposed";

    /// <summary>Saved as a display draft as the model wrote it.</summary>
    public const string Accepted = "accepted";

    /// <summary>Saved as a display draft after the editor changed it.</summary>
    public const string Edited = "edited";

    /// <summary>Dismissed by the editor.</summary>
    public const string Rejected = "rejected";

    public static bool IsDecided(string disposition) => disposition is Accepted or Edited or Rejected;
}

/// <summary>
/// A format the assistant created (the <see cref="Capabilities.Format"/> capability), kept so the editor can apply it
/// later and so the training loop (F4) can learn from what editors did with it. It holds the display tree (layout only:
/// property keys, node kinds, tokens) and the post's <b>features</b> as numbers and buckets, never the post's text:
/// <see cref="Features"/> is a small JSON object of counts (words bucket, images, videos, audio, galleries, quotes,
/// sections) and the category id. One row per proposal; <see cref="Decide"/> records the editor's disposition once.
/// </summary>
public sealed class FormatProposal : AggregateRoot<long>, ITenantOwned
{
    public const int PatchIdLength = 32;
    public const int UserIdLength = 128;
    public const int KindLength = 128;
    public const int KeyLength = 64;
    public const int CultureLength = 16;
    public const int DeviceLength = 16;
    public const int DispositionLength = 16;
    public const int ServedByLength = 160;
    public const int FeaturesLength = 1000;
    public const int ExamplesLength = 1000;
    public const int TitleLength = 1000;

    /// <summary>The largest tree (JSON) a proposal keeps; DynamicFields' own limit is 200 nodes per tree.</summary>
    public const int MaxTreeLength = 200_000;

    private FormatProposal() { } // EF Core

    public string TenantId { get; set; } = "";

    /// <summary>The suggestion's id (<c>SuggestionPatch.Id</c>): Apply and Reject name it.</summary>
    public string PatchId { get; private set; } = "";

    public string JobId { get; private set; } = "";
    public string UserId { get; private set; } = "";

    /// <summary>The post kind: its root field key, e.g. <c>post.news</c>.</summary>
    public string PostKind { get; private set; } = "";

    /// <summary>The field version the tree was written and checked against.</summary>
    public int FieldVersion { get; private set; }

    /// <summary>The display key, <c>full-…</c>.</summary>
    public string DisplayKey { get; private set; } = "";

    /// <summary>The display's title per language, as JSON (<c>{ "en": …, "ar": … }</c>).</summary>
    public string Title { get; private set; } = "{}";

    public string Culture { get; private set; } = "";
    public string? Device { get; private set; }

    /// <summary>The post the format was made for, if any (its id only).</summary>
    public int? PostId { get; private set; }

    /// <summary>The post's features (counts and buckets, no text), as JSON.</summary>
    public string Features { get; private set; } = "{}";

    /// <summary>The display keys given to the model as examples, best first, comma separated.</summary>
    public string Examples { get; private set; } = "";

    /// <summary>What served the model call, e.g. <c>ollama:qwen3:4b</c>.</summary>
    public string ServedBy { get; private set; } = "";

    /// <summary>Whether the proposed tree passed the checks (SEO roles included). An invalid one is never saved.</summary>
    public bool Valid { get; private set; }

    /// <summary>Model rounds after the first (0 or 1).</summary>
    public int Repairs { get; private set; }

    /// <summary>The trees the model proposed (after the safe fixes), as DynamicFields' <c>trees</c> JSON.</summary>
    public string ProposedTrees { get; private set; } = "{}";

    /// <summary>The trees the editor saved (null until applied; equal to the proposal when accepted as is).</summary>
    public string? SavedTrees { get; private set; }

    public int ProposedNodes { get; private set; }

    /// <summary>Nodes the editor added, removed or changed before saving (0 when accepted as is).</summary>
    public int? ChangedNodes { get; private set; }

    /// <summary>See <see cref="FormatDispositions"/>.</summary>
    public string Disposition { get; private set; } = FormatDispositions.Proposed;

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    public static FormatProposal Create(string patchId, string jobId, string userId, string postKind, int fieldVersion, string displayKey,
        string title, string culture, string? device, int? postId, string features, IReadOnlyList<string> examples, string servedBy,
        bool valid, int repairs, string proposedTrees, int proposedNodes, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(patchId) || patchId.Length > PatchIdLength) throw new DomainException("A proposal needs its suggestion id.");
        if (string.IsNullOrWhiteSpace(userId)) throw new DomainException("A proposal needs the user who asked for it.");
        if (string.IsNullOrWhiteSpace(postKind) || postKind.Length > KindLength) throw new DomainException("A proposal needs its post kind.");
        if (string.IsNullOrWhiteSpace(displayKey) || displayKey.Length > KeyLength) throw new DomainException("A proposal needs its display key.");
        if (proposedTrees.Length > MaxTreeLength) throw new DomainException("The proposed trees are too large to keep.");
        return new FormatProposal
        {
            PatchId = patchId,
            JobId = Cut(jobId, PatchIdLength),
            UserId = Cut(userId, UserIdLength),
            PostKind = postKind,
            FieldVersion = fieldVersion,
            DisplayKey = displayKey,
            Title = Cut(title, TitleLength),
            Culture = Cut(culture, CultureLength),
            Device = device is null ? null : Cut(device, DeviceLength),
            PostId = postId is > 0 ? postId : null,
            Features = Cut(features, FeaturesLength),
            Examples = Cut(string.Join(",", examples), ExamplesLength),
            ServedBy = Cut(servedBy, ServedByLength),
            Valid = valid,
            Repairs = Math.Max(0, repairs),
            ProposedTrees = proposedTrees,
            ProposedNodes = Math.Max(0, proposedNodes),
            CreatedAt = now
        };
    }

    /// <summary>The editor saved the format: as proposed (<paramref name="changedNodes"/> 0) or changed.</summary>
    public void Apply(string savedTrees, int changedNodes, DateTimeOffset now)
    {
        if (FormatDispositions.IsDecided(Disposition) && Disposition != FormatDispositions.Rejected)
            throw new DomainException("This format was applied already.");
        if (savedTrees.Length > MaxTreeLength) throw new DomainException("The saved trees are too large to keep.");
        SavedTrees = savedTrees;
        ChangedNodes = Math.Max(0, changedNodes);
        Disposition = changedNodes == 0 ? FormatDispositions.Accepted : FormatDispositions.Edited;
        DecidedAt = now;
    }

    /// <summary>The editor dismissed the format (an applied one stays applied).</summary>
    public void Reject(DateTimeOffset now)
    {
        if (Disposition is FormatDispositions.Accepted or FormatDispositions.Edited)
            throw new DomainException("This format was applied already; delete its display draft in DynamicFields instead.");
        Disposition = FormatDispositions.Rejected;
        DecidedAt = now;
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>A proposal by its suggestion id.</summary>
public sealed class FormatProposalByPatchSpec : SingleResultSpecification<FormatProposal>
{
    public FormatProposalByPatchSpec(string patchId) => Query.Where(p => p.PatchId == patchId);
}

/// <summary>Proposals made since a time (oldest first), optionally of one post kind: the training export.</summary>
public sealed class FormatProposalsSinceSpec : Specification<FormatProposal>
{
    public FormatProposalsSinceSpec(DateTimeOffset since, string? postKind, int take)
    {
        Query.Where(p => p.CreatedAt >= since);
        if (!string.IsNullOrWhiteSpace(postKind)) Query.Where(p => p.PostKind == postKind);
        Query.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Take(take);
    }
}

/// <summary>Accepted and edited proposals of a post kind, newest first (for few-shot examples of what editors kept).</summary>
public sealed class KeptFormatProposalsSpec : Specification<FormatProposal>
{
    public KeptFormatProposalsSpec(string postKind, int take) =>
        Query.Where(p => p.PostKind == postKind && (p.Disposition == FormatDispositions.Accepted || p.Disposition == FormatDispositions.Edited))
            .OrderByDescending(p => p.DecidedAt).Take(take);
}
