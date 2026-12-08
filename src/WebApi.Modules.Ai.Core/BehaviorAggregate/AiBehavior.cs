using Ardalis.Specification;

namespace soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;

/// <summary>
/// The kinds of behavior event (A5). A closed list: an event is one of these, with at most one short token from a closed list
/// of its own (<see cref="BehaviorEvents.SubjectFor"/>), and never any text, id or content of the post.
/// </summary>
public static class BehaviorEventTypes
{
    /// <summary>The editor switched the studio's view; the subject is the view (desktop, tablet, mobile, amp).</summary>
    public const string ViewSwitched = "view-switched";

    /// <summary>The editor selected another part of the design. No subject: which part is not recorded.</summary>
    public const string SelectionChanged = "selection-changed";

    /// <summary>The editor saved the post in the studio (its design, a text or a value; the studio's IStudioCommits). No subject.</summary>
    public const string Saved = "saved";

    /// <summary>The editor published the post's design in the studio (a republish too). No subject.</summary>
    public const string Published = "published";

    /// <summary>The editor chose a shortcut chip; the subject is the shortcut's id.</summary>
    public const string ShortcutUsed = "shortcut-used";

    public static IReadOnlyList<string> All { get; } = [ViewSwitched, SelectionChanged, Saved, Published, ShortcutUsed];

    public static bool IsKnown(string? type) => type is not null && All.Contains(type, StringComparer.Ordinal);
}

/// <summary>What a behavior event may carry besides its type: nothing free-form.</summary>
public static class BehaviorEvents
{
    public const int SubjectLength = 24;

    /// <summary>The views a studio designs (the Content Designer's).</summary>
    public static IReadOnlyList<string> Views { get; } = ["desktop", "tablet", "mobile", "amp"];

    /// <summary>The shortcut chips the panel offers (see the use cases' shortcut library).</summary>
    public static IReadOnlyList<string> Shortcuts { get; } = ["seo", "deep-review", "compose", "rephrase", "explain", "style"];

    /// <summary>
    /// Whether <paramref name="subject"/> is acceptable for <paramref name="type"/>: a view for a view switch, a capability for a
    /// shortcut, nothing for the rest. Anything else is refused, so the subject can never smuggle text in.
    /// </summary>
    public static bool SubjectFor(string type, string? subject) => type switch
    {
        BehaviorEventTypes.ViewSwitched => subject is not null && Views.Contains(subject, StringComparer.Ordinal),
        BehaviorEventTypes.ShortcutUsed => subject is not null && Shortcuts.Contains(subject, StringComparer.Ordinal),
        _ => subject is null
    };
}

/// <summary>
/// One thing an editor did in the studio, as the assistant's shortcuts learn from it. By design it holds no text and no content: a
/// type, one token from a closed list, the kind of post (a field key) and the time. The desk (role and unit) is not stored: it is looked up when chips are asked for. Recorded only while the tenant has tracking on and the user has not opted out; read
/// back only by the user who made it and by their managers (<c>ai.behavior.team</c> on one of their units); expires
/// (<c>Ai:BehaviorRetentionDays</c>, counted from <see cref="OccurredAt"/>) and is purged.
/// </summary>
public sealed class AiBehaviorEvent : AggregateRoot<long>, ITenantOwned
{
    public const int UserIdLength = 128;
    public const int KindLength = 128;

    private AiBehaviorEvent() { } // EF Core

    public string TenantId { get; set; } = "";
    public string UserId { get; private set; } = "";
    public string Type { get; private set; } = "";
    public string? Subject { get; private set; }
    public string? PostKind { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>After this the event is purged and no longer used; null: kept until the user or the tenant deletes it.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    public static AiBehaviorEvent Record(string userId, string type, string? subject, string? postKind,
        DateTimeOffset now, int retentionDays)
    {
        if (string.IsNullOrWhiteSpace(userId)) throw new DomainException("A behavior event needs its user.");
        if (!BehaviorEventTypes.IsKnown(type)) throw new DomainException($"Unknown behavior event '{type}'.");
        if (!BehaviorEvents.SubjectFor(type, subject)) throw new DomainException($"'{type}' does not take the subject '{subject}'.");
        return new AiBehaviorEvent
        {
            UserId = Cut(userId, UserIdLength), Type = type, Subject = subject, PostKind = postKind is { Length: > 0 } ? Cut(postKind, KindLength) : null,
            OccurredAt = now,
            ExpiresAt = retentionDays > 0 ? now.AddDays(retentionDays) : null
        };
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>A user's own choice about being tracked (one row per user): the opt-out. No row: the user has not opted out.</summary>
public sealed class AiBehaviorPreference : AggregateRoot<int>, ITenantOwned
{
    private AiBehaviorPreference() { } // EF Core

    public string TenantId { get; set; } = "";
    public string UserId { get; private set; } = "";
    public bool OptedOut { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static AiBehaviorPreference Create(string userId, bool optedOut, DateTimeOffset now) =>
        new() { UserId = userId.Length <= AiBehaviorEvent.UserIdLength ? userId : userId[..AiBehaviorEvent.UserIdLength], OptedOut = optedOut, UpdatedAt = now };

    public void Set(bool optedOut, DateTimeOffset now)
    {
        OptedOut = optedOut;
        UpdatedAt = now;
    }
}

/// <summary>The user's own events since a time, newest first.</summary>
public sealed class BehaviorOfUserSpec : Specification<AiBehaviorEvent>
{
    public BehaviorOfUserSpec(string userId, DateTimeOffset since, DateTimeOffset now, int take)
    {
        Query.Where(e => e.UserId == userId && e.OccurredAt >= since && (e.ExpiresAt == null || e.ExpiresAt > now))
            .OrderByDescending(e => e.OccurredAt).Take(take);
    }
}

/// <summary>All of the user's events (to delete or count them).</summary>
public sealed class AllBehaviorOfUserSpec : Specification<AiBehaviorEvent>
{
    public AllBehaviorOfUserSpec(string userId) => Query.Where(e => e.UserId == userId);
}

/// <summary>
/// Events past their expiry (purged), or every event of the tenant when <paramref name="now"/> is null. An event is expired when
/// its stamped <see cref="AiBehaviorEvent.ExpiresAt"/> has passed, or when it is older than <paramref name="retentionDays"/> as the
/// setting is now (so shortening the retention also applies to events stored before).
/// </summary>
public sealed class ExpiredBehaviorSpec : Specification<AiBehaviorEvent>
{
    public ExpiredBehaviorSpec(DateTimeOffset? now, int retentionDays = 0)
    {
        if (now is not { } at) return;
        if (BehaviorRetention.Cutoff(at, retentionDays) is { } cutoff)
            Query.Where(e => (e.ExpiresAt != null && e.ExpiresAt <= at) || e.OccurredAt < cutoff);
        else
            Query.Where(e => e.ExpiresAt != null && e.ExpiresAt <= at);
    }
}

/// <summary>The retention window of behavior events.</summary>
public static class BehaviorRetention
{
    /// <summary>The oldest time an event may have to be kept now; null when <paramref name="retentionDays"/> is 0 (kept until deleted).</summary>
    public static DateTimeOffset? Cutoff(DateTimeOffset now, int retentionDays) => retentionDays > 0 ? now.AddDays(-retentionDays) : null;

    /// <summary>The later of <paramref name="since"/> and the retention cutoff: events older than that are not read.</summary>
    public static DateTimeOffset Since(DateTimeOffset since, DateTimeOffset now, int retentionDays) =>
        Cutoff(now, retentionDays) is { } cutoff && cutoff > since ? cutoff : since;
}

/// <summary>The events of some users (a manager's team) since a time and still unexpired, newest first.</summary>
public sealed class BehaviorOfUsersSpec : Specification<AiBehaviorEvent>
{
    public BehaviorOfUsersSpec(IReadOnlyCollection<string> userIds, DateTimeOffset since, DateTimeOffset now)
    {
        var ids = userIds.ToList();
        Query.Where(e => ids.Contains(e.UserId) && e.OccurredAt >= since && (e.ExpiresAt == null || e.ExpiresAt > now))
            .OrderByDescending(e => e.OccurredAt);
    }
}

/// <summary>The user's opt-out row.</summary>
public sealed class BehaviorPreferenceOfUserSpec : Specification<AiBehaviorPreference>
{
    public BehaviorPreferenceOfUserSpec(string userId) => Query.Where(p => p.UserId == userId);
}
