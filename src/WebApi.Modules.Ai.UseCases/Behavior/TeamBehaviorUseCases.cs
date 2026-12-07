using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;

/// <summary>A person of a manager's team: their user id (the token subject), their name, and the units they are a member of in it.</summary>
public sealed record TeamPerson(string UserId, string? DisplayName, IReadOnlyList<string> Units);

/// <summary>
/// The people a manager's team is made of, from Organization (read as the caller, so their rights apply). Scopes are grant scopes
/// of <see cref="AiPermissions.BehaviorTeam"/>: <c>unit:{id}</c> names a unit and every unit below it; <c>tenant</c> every unit of
/// the tenant. A team is the people with a current membership (begun, not ended) of one of those units.
/// </summary>
public interface ITeamDirectory
{
    Task<IReadOnlyList<TeamPerson>> MembersAsync(IReadOnlyCollection<string> scopes, CallerCredentials caller, CancellationToken ct);
}

/// <summary>One person of the caller's team and what is stored about them (within the retention).</summary>
public sealed record TeamMemberBehavior(string UserId, string? DisplayName, IReadOnlyList<string> Units, int StoredEvents, DateTimeOffset? LastEventAt);

/// <summary>Who the caller manages, as the server decides it: the scopes of their <c>ai.behavior.team</c> grants, then Organization's members.</summary>
internal static class Team
{
    /// <summary>The caller's team scopes: <c>tenant</c> or <c>unit:*</c> grants of <see cref="AiPermissions.BehaviorTeam"/> (others mean nothing here).</summary>
    public static async Task<IReadOnlyList<string>> ScopesAsync(IAccessScopes access, CancellationToken ct) =>
        [.. (await access.ScopesAsync(AiPermissions.BehaviorTeam, ct))
            .Where(s => s.Equals(AccessScopeNames.Tenant, StringComparison.OrdinalIgnoreCase) || s.StartsWith(AccessScopeNames.UnitPrefix, StringComparison.OrdinalIgnoreCase))];

    /// <summary>The caller's team without the caller (whose own events are on <c>/behavior/mine</c>).</summary>
    public static async Task<IReadOnlyList<TeamPerson>> MembersAsync(string userId, IReadOnlyList<string> scopes, ITeamDirectory directory,
        CallerCredentials caller, CancellationToken ct) =>
        [.. (await directory.MembersAsync(scopes, caller, ct)).Where(p => !string.Equals(p.UserId, userId, StringComparison.Ordinal))];

    public const string NoTeam = "You manage no team here: ai.behavior.team is granted on units (through an Organization position such as Manager).";
}

/// <summary>The grant scopes the team view understands (the platform's and Organization's spellings, repeated: no reference to either).</summary>
public static class AccessScopeNames
{
    public const string Tenant = "tenant";
    public const string UnitPrefix = "unit:";
}

/// <summary>
/// GET /behavior/team: the people the caller manages (members of the units where the caller holds <c>ai.behavior.team</c>, and of the
/// units below them), each with how many events are stored about them. Forbidden without such a grant.
/// </summary>
public sealed record ListTeamBehaviorQuery(CallerCredentials Caller) : IQuery<Result<IReadOnlyList<TeamMemberBehavior>>>;

public sealed class ListTeamBehaviorHandler(IAccessScopes access, ITeamDirectory directory, IReadRepository<AiBehaviorEvent> events,
    IOptions<AiOptions> options, TimeProvider clock) : IQueryHandler<ListTeamBehaviorQuery, Result<IReadOnlyList<TeamMemberBehavior>>>
{
    public async ValueTask<Result<IReadOnlyList<TeamMemberBehavior>>> Handle(ListTeamBehaviorQuery query, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<IReadOnlyList<TeamMemberBehavior>>.Unauthorized();
        var scopes = await Team.ScopesAsync(access, ct);
        if (scopes.Count == 0) return Result<IReadOnlyList<TeamMemberBehavior>>.Forbidden(Team.NoTeam);

        IReadOnlyList<TeamPerson> people;
        try { people = await Team.MembersAsync(userId, scopes, directory, query.Caller, ct); }
        catch (ModuleUnavailableException e) { return Result<IReadOnlyList<TeamMemberBehavior>>.Unavailable(e.Message); }
        if (people.Count == 0) return Result<IReadOnlyList<TeamMemberBehavior>>.Success([]);

        var now = clock.GetUtcNow();
        var since = BehaviorRetention.Since(DateTimeOffset.MinValue, now, options.Value.BehaviorRetentionDays);
        var stored = (await events.ListAsync(new BehaviorOfUsersSpec([.. people.Select(p => p.UserId)], since, now), ct))
            .GroupBy(e => e.UserId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Last: g.Max(e => e.OccurredAt)), StringComparer.Ordinal);
        return people
            .Select(p => stored.TryGetValue(p.UserId, out var s)
                ? new TeamMemberBehavior(p.UserId, p.DisplayName, p.Units, s.Count, s.Last)
                : new TeamMemberBehavior(p.UserId, p.DisplayName, p.Units, 0, null))
            .OrderBy(p => p.DisplayName ?? p.UserId, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}

/// <summary>
/// GET /behavior/team/{userId}/events: one team member's newest events, as they see them on their own privacy page. Forbidden when
/// the person is not in the caller's team now (the server checks it on every call, whatever the page shows).
/// </summary>
public sealed record ListTeamMemberBehaviorQuery(string UserId, CallerCredentials Caller, int Take = 100) : IQuery<Result<IReadOnlyList<BehaviorEventView>>>;

public sealed class ListTeamMemberBehaviorHandler(IAccessScopes access, ITeamDirectory directory, IReadRepository<AiBehaviorEvent> events,
    IOptions<AiOptions> options, TimeProvider clock) : IQueryHandler<ListTeamMemberBehaviorQuery, Result<IReadOnlyList<BehaviorEventView>>>
{
    public const string NotInTeam = "This person is not in a team you manage.";

    public async ValueTask<Result<IReadOnlyList<BehaviorEventView>>> Handle(ListTeamMemberBehaviorQuery query, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<IReadOnlyList<BehaviorEventView>>.Unauthorized();
        var scopes = await Team.ScopesAsync(access, ct);
        if (scopes.Count == 0) return Result<IReadOnlyList<BehaviorEventView>>.Forbidden(Team.NoTeam);

        IReadOnlyList<TeamPerson> people;
        try { people = await Team.MembersAsync(userId, scopes, directory, query.Caller, ct); }
        catch (ModuleUnavailableException e) { return Result<IReadOnlyList<BehaviorEventView>>.Unavailable(e.Message); }
        if (!people.Any(p => string.Equals(p.UserId, query.UserId, StringComparison.Ordinal)))
            return Result<IReadOnlyList<BehaviorEventView>>.Forbidden(NotInTeam);

        var now = clock.GetUtcNow();
        var since = BehaviorRetention.Since(DateTimeOffset.MinValue, now, options.Value.BehaviorRetentionDays);
        var list = await events.ListAsync(new BehaviorOfUserSpec(query.UserId, since, now, Math.Clamp(query.Take, 1, 500)), ct);
        return list.Select(e => new BehaviorEventView(e.Type, e.Subject, e.PostKind, e.OccurredAt)).ToList();
    }
}
