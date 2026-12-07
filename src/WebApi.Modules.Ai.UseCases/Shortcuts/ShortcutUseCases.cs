using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Shortcuts;

/// <summary>
/// The caller's desk now, from Shifts: the role they hold in their running shift (its key and English name, whether it leads the
/// shift) and the Organization unit of that shift. Null when they are not on a shift or Shifts is not there.
/// </summary>
public sealed record DeskInfo(string RoleKey, string? RoleName, bool IsLead, Guid? UnitId);

/// <summary>Reads the caller's desk from Shifts, as the caller (their rights apply).</summary>
public interface IDeskReader
{
    Task<DeskInfo?> GetAsync(string userId, CallerCredentials caller, CancellationToken ct);
}

/// <summary>One entry of the library: what the panel does, the capability that serves it and the signals that favor it.</summary>
/// <param name="Id">The chip's id (one of <see cref="BehaviorEvents.Shortcuts"/>).</param>
/// <param name="Capability">The capability that serves it (a capability whose policy is off hides the chip).</param>
/// <param name="Base">The score every desk starts from: what is useful to anyone.</param>
/// <param name="RoleTokens">Words of a role's key or name that favor the chip (the desk's role is matched case-insensitively).</param>
/// <param name="Views">Studio views that favor the chip.</param>

public sealed record ShortcutDefinition(string Id, string Capability, double Base, string[] RoleTokens, string[] Views, bool NeedsEscalate = false);

/// <summary>
/// The smart library defaults: every chip with its base score and what favors it. A desk is matched by the words of its role
/// (the key and the name), so an organization's own role keys work without configuration: a "sub-editor" gets the rewrite and SEO
/// chips first, a "layout designer" the analysis and styling ones.
/// </summary>
public static class ShortcutLibrary
{
    public static IReadOnlyList<ShortcutDefinition> Defaults { get; } =
    [
        new("seo", Capabilities.Seo, 3, ["seo", "editor", "chief", "desk", "publish", "web", "digital", "منتج", "محرر", "رئيس"], []),
        new("compose", Capabilities.Compose, 2, ["writer", "reporter", "journalist", "author", "correspondent", "مراسل", "كاتب"], []),
        new("rephrase", Capabilities.Compose, 2, ["sub", "copy", "proof", "translat", "editor", "مترجم", "مدقق", "محرر"], []),
        new("explain", Capabilities.Analyze, 1, ["design", "layout", "producer", "qa", "check", "مصمم", "إخراج"], []),
        new("style", Capabilities.Analyze, 1, ["design", "layout", "artist", "visual", "photo", "مصمم", "إخراج"], ["mobile", "amp"]),
        new("deep-review", Capabilities.Seo, 0.5, ["chief", "lead", "manager", "head", "رئيس", "مدير"], [], NeedsEscalate: true)
    ];
}

/// <summary>One chip of <c>GET /shortcuts/next</c>. <see cref="Reason"/>: <c>role</c> (the desk's role favors it), <c>recent</c> (the user's own recent use) or <c>default</c>.</summary>
public sealed record ShortcutChip(string Id, string Capability, string Reason);

/// <summary>The chips, in order, and what they were adapted to: <see cref="RoleKey"/> the desk's role (null: no running shift), <see cref="Personalized"/> the user's own recent behavior counted.</summary>
public sealed record NextShortcuts(IReadOnlyList<ShortcutChip> Chips, string? RoleKey, bool Personalized);

/// <summary>
/// GET /shortcuts/next?postKind=&amp;view=: the next AI actions to offer in the Assistant panel. Signals, all the caller's own: the role
/// and unit of their running shift (Shifts), the studio view, and, only while tracking is active for them, how often they recently
/// used each chip and which views they work in. Nothing about anyone else, and nothing is stored by asking.
/// </summary>
public sealed record GetNextShortcutsQuery(string? PostKind, string? View, CallerCredentials Caller) : IQuery<Result<NextShortcuts>>;

public sealed class GetNextShortcutsHandler(IAccessScopes access, IDeskReader desks, IReadRepository<AiSettings> settings,
    IReadRepository<AiBehaviorPreference> preferences, IReadRepository<AiBehaviorEvent> events, AiRouter router, IOptions<AiOptions> options,
    TimeProvider clock) : IQueryHandler<GetNextShortcutsQuery, Result<NextShortcuts>>
{
    public async ValueTask<Result<NextShortcuts>> Handle(GetNextShortcutsQuery query, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<NextShortcuts>.Unauthorized();
        var tenant = await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) ?? AiSettings.Default();
        var state = await BehaviorState.ReadAsync(userId, settings, preferences, ct);

        DeskInfo? desk = null;
        try { desk = await desks.GetAsync(userId, query.Caller, ct); }
        catch (ModuleUnavailableException) { /* no desk: the defaults */ }

        var now = clock.GetUtcNow();
        IReadOnlyList<AiBehaviorEvent> recent = state.Active
            ? await events.ListAsync(new BehaviorOfUserSpec(userId,
                BehaviorRetention.Since(now.AddDays(-options.Value.ShortcutRecentDays), now, options.Value.BehaviorRetentionDays), now, 500), ct)
            : [];

        var mayEscalate = await access.HasPermissionAsync(AiPermissions.Escalate, ct);
        var view = query.View?.Trim().ToLowerInvariant();
        var scored = new List<(ShortcutDefinition Def, double Score, string Reason)>();
        foreach (var def in ShortcutLibrary.Defaults)
        {
            if (tenant.PolicyFor(def.Capability).Mode == RoutingMode.Off) continue;
            if (def.NeedsEscalate && !(mayEscalate && (await router.EscalationAsync(def.Capability, ct)).IsSuccess)) continue;

            var role = desk is not null && Matches(def.RoleTokens, desk) ? 3.0 : 0;
            if (desk is { IsLead: true } && def.NeedsEscalate) role += 1;
            var used = recent.Count(e => e.Type == BehaviorEventTypes.ShortcutUsed && e.Subject == def.Id);
            var habit = Math.Min(2.0, used * 0.5);
            var places = view is { Length: > 0 } && def.Views.Contains(view, StringComparer.Ordinal) ? 1.0
                : def.Views.Length > 0 && recent.Count(e => e.Type == BehaviorEventTypes.ViewSwitched && e.Subject is not null && def.Views.Contains(e.Subject)) >= 3 ? 0.5 : 0;
            var reason = role > 0 ? "role" : habit > 0 ? "recent" : "default";
            scored.Add((def, def.Base + role + habit + places, reason));
        }

        // Highest score first; equal scores keep the library's order, so the answer is stable.
        var chips = scored
            .Select((s, i) => (s, i))
            .OrderByDescending(x => x.s.Score).ThenBy(x => x.i)
            .Take(Math.Max(1, options.Value.ShortcutCount))
            .Select(x => new ShortcutChip(x.s.Def.Id, x.s.Def.Capability, x.s.Reason))
            .ToList();
        return new NextShortcuts(chips, desk?.RoleKey, recent.Count > 0);
    }

    private static bool Matches(string[] tokens, DeskInfo desk)
    {
        var text = $"{desk.RoleKey} {desk.RoleName}".ToLowerInvariant();
        return tokens.Any(t => text.Contains(t, StringComparison.Ordinal));
    }
}
