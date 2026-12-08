using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;

/// <summary>One thing the editor did, as the panel reports it: a type, at most one token from its closed list, and the post's kind.</summary>
public sealed record BehaviorEventInput(string Type, string? Subject = null, string? PostKind = null);

/// <summary>The body of <c>POST /behavior</c>.</summary>
public sealed record RecordBehaviorRequest(IReadOnlyList<BehaviorEventInput> Events);

/// <summary>What recording did: <see cref="Reason"/> says why nothing was stored (<c>tenant-off</c>, <c>opted-out</c>).</summary>
public sealed record BehaviorRecorded(int Recorded, string? Reason);

/// <summary>
/// POST /behavior: the studio's events from the panel. Checked first (the types and tokens are closed lists, so no text gets in), then
/// stored only while the tenant has tracking on and this user has not opted out; otherwise nothing is stored. Expired events of the
/// tenant are purged on the way.
/// </summary>
public sealed record RecordBehaviorCommand(RecordBehaviorRequest Request) : ICommand<Result<BehaviorRecorded>>;

public sealed class RecordBehaviorHandler(IAccessScopes access, IReadRepository<AiSettings> settings, IReadRepository<AiBehaviorPreference> preferences,
    IRepository<AiBehaviorEvent> events, IOptions<AiOptions> options, TimeProvider clock) : ICommandHandler<RecordBehaviorCommand, Result<BehaviorRecorded>>
{
    public async ValueTask<Result<BehaviorRecorded>> Handle(RecordBehaviorCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<BehaviorRecorded>.Unauthorized();
        var input = command.Request.Events;
        if (input is not { Count: > 0 } || input.Count > options.Value.BehaviorBatchSize)
            return Result<BehaviorRecorded>.Invalid(new ValidationError(nameof(command.Request.Events), $"Send 1 to {options.Value.BehaviorBatchSize} events."));
        var errors = input
            .Where(e => !BehaviorEventTypes.IsKnown(e.Type) || !BehaviorEvents.SubjectFor(e.Type, e.Subject))
            .Select(e => new ValidationError(nameof(e.Type), $"'{e.Type}' with the subject '{e.Subject}' is not a behavior event."))
            .ToList();
        if (errors.Count > 0) return Result<BehaviorRecorded>.Invalid(errors);

        var state = await BehaviorState.ReadAsync(userId, settings, preferences, ct);
        if (!state.Active) return new BehaviorRecorded(0, state.TenantTracking ? "opted-out" : "tenant-off");

        var now = clock.GetUtcNow();
        await events.DeleteRangeAsync(new ExpiredBehaviorSpec(now, options.Value.BehaviorRetentionDays), ct);
        foreach (var e in input)
            await events.AddAsync(AiBehaviorEvent.Record(userId, e.Type, e.Subject, e.PostKind, now, options.Value.BehaviorRetentionDays), ct);
        return new BehaviorRecorded(input.Count, null);
    }
}

/// <summary>Whether behavior is recorded for one user now: the tenant has it on and the user has not opted out.</summary>
public readonly record struct BehaviorState(bool TenantTracking, bool OptedOut)
{
    public bool Active => TenantTracking && !OptedOut;

    public static async Task<BehaviorState> ReadAsync(string userId, IReadRepository<AiSettings> settings, IReadRepository<AiBehaviorPreference> preferences,
        CancellationToken ct)
    {
        var tenant = await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) ?? AiSettings.Default();
        var preference = await preferences.FirstOrDefaultAsync(new BehaviorPreferenceOfUserSpec(userId), ct);
        return new BehaviorState(tenant.TrackBehavior, preference?.OptedOut ?? false);
    }
}

/// <summary>What the privacy page shows the user about tracking.</summary>
/// <param name="TenantTracking">The organization has behavior tracking on (on by default).</param>
/// <param name="OptedOut">This user opted out.</param>
/// <param name="Active">Events of this user are recorded now.</param>
/// <param name="RetentionDays">How long events are kept (0: until deleted).</param>
/// <param name="StoredEvents">How many events of this user are stored.</param>
/// <param name="EventTypes">Every kind of event that can be recorded (the whole list; none carries text).</param>
public sealed record BehaviorPrivacy(bool TenantTracking, bool OptedOut, bool Active, int RetentionDays, int StoredEvents, IReadOnlyList<string> EventTypes);

/// <summary>GET /behavior/privacy: the caller's own tracking state.</summary>
public sealed record GetBehaviorPrivacyQuery : IQuery<Result<BehaviorPrivacy>>;

public sealed class GetBehaviorPrivacyHandler(IAccessScopes access, IReadRepository<AiSettings> settings, IReadRepository<AiBehaviorPreference> preferences,
    IReadRepository<AiBehaviorEvent> events, IOptions<AiOptions> options) : IQueryHandler<GetBehaviorPrivacyQuery, Result<BehaviorPrivacy>>
{
    public async ValueTask<Result<BehaviorPrivacy>> Handle(GetBehaviorPrivacyQuery query, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<BehaviorPrivacy>.Unauthorized();
        var state = await BehaviorState.ReadAsync(userId, settings, preferences, ct);
        var stored = await events.CountAsync(new AllBehaviorOfUserSpec(userId), ct);
        return new BehaviorPrivacy(state.TenantTracking, state.OptedOut, state.Active, options.Value.BehaviorRetentionDays, stored, BehaviorEventTypes.All);
    }
}

/// <summary>PUT /behavior/privacy: the caller opts out or back in. Opting out deletes the caller's stored events at once.</summary>
public sealed record SetBehaviorOptOutCommand(bool OptedOut) : ICommand<Result<BehaviorPrivacy>>;

public sealed class SetBehaviorOptOutHandler(IAccessScopes access, IRepository<AiBehaviorPreference> preferences, IRepository<AiBehaviorEvent> events,
    IReadRepository<AiSettings> settings, IOptions<AiOptions> options, TimeProvider clock) : ICommandHandler<SetBehaviorOptOutCommand, Result<BehaviorPrivacy>>
{
    public async ValueTask<Result<BehaviorPrivacy>> Handle(SetBehaviorOptOutCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<BehaviorPrivacy>.Unauthorized();
        var now = clock.GetUtcNow();
        var preference = await preferences.FirstOrDefaultAsync(new BehaviorPreferenceOfUserSpec(userId), ct);
        if (preference is null) await preferences.AddAsync(AiBehaviorPreference.Create(userId, command.OptedOut, now), ct);
        else
        {
            preference.Set(command.OptedOut, now);
            await preferences.UpdateAsync(preference, ct);
        }

        if (command.OptedOut) await events.DeleteRangeAsync(new AllBehaviorOfUserSpec(userId), ct);
        var tenant = await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) ?? AiSettings.Default();
        var stored = command.OptedOut ? 0 : await events.CountAsync(new AllBehaviorOfUserSpec(userId), ct);
        return new BehaviorPrivacy(tenant.TrackBehavior, command.OptedOut, tenant.TrackBehavior && !command.OptedOut, options.Value.BehaviorRetentionDays,
            stored, BehaviorEventTypes.All);
    }
}

/// <summary>One stored event, as its user sees it.</summary>
public sealed record BehaviorEventView(string Type, string? Subject, string? PostKind, DateTimeOffset OccurredAt);

/// <summary>GET /behavior/mine: the caller's own newest events within the retention (nobody else's: managers use the team routes).</summary>
public sealed record ListMyBehaviorQuery(int Take = 100) : IQuery<Result<IReadOnlyList<BehaviorEventView>>>;

public sealed class ListMyBehaviorHandler(IAccessScopes access, IReadRepository<AiBehaviorEvent> events, IOptions<AiOptions> options, TimeProvider clock)
    : IQueryHandler<ListMyBehaviorQuery, Result<IReadOnlyList<BehaviorEventView>>>
{
    public async ValueTask<Result<IReadOnlyList<BehaviorEventView>>> Handle(ListMyBehaviorQuery query, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<IReadOnlyList<BehaviorEventView>>.Unauthorized();
        var now = clock.GetUtcNow();
        var since = BehaviorRetention.Since(DateTimeOffset.MinValue, now, options.Value.BehaviorRetentionDays);
        var list = await events.ListAsync(new BehaviorOfUserSpec(userId, since, now, Math.Clamp(query.Take, 1, 500)), ct);
        return list.Select(e => new BehaviorEventView(e.Type, e.Subject, e.PostKind, e.OccurredAt)).ToList();
    }
}

/// <summary>DELETE /behavior/mine: the caller deletes all their stored events; returns how many.</summary>
public sealed record DeleteMyBehaviorCommand : ICommand<Result<int>>;

public sealed class DeleteMyBehaviorHandler(IAccessScopes access, IRepository<AiBehaviorEvent> events) : ICommandHandler<DeleteMyBehaviorCommand, Result<int>>
{
    public async ValueTask<Result<int>> Handle(DeleteMyBehaviorCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<int>.Unauthorized();
        var all = await events.ListAsync(new AllBehaviorOfUserSpec(userId), ct);
        await events.DeleteRangeAsync(all, ct);
        return all.Count;
    }
}

/// <summary>
/// Removes the tenant's expired behavior events (past their stamped expiry, or older than <c>Ai:BehaviorRetentionDays</c> as it is
/// now). Run on every recording and, for every tenant, by the module's purge job.
/// </summary>
public sealed record PurgeBehaviorCommand : ICommand<Result<int>>;

public sealed class PurgeBehaviorHandler(IRepository<AiBehaviorEvent> events, IOptions<AiOptions> options, TimeProvider clock)
    : ICommandHandler<PurgeBehaviorCommand, Result<int>>
{
    public async ValueTask<Result<int>> Handle(PurgeBehaviorCommand command, CancellationToken ct)
    {
        var expired = await events.ListAsync(new ExpiredBehaviorSpec(clock.GetUtcNow(), options.Value.BehaviorRetentionDays), ct);
        if (expired.Count > 0) await events.DeleteRangeAsync(expired, ct);
        return expired.Count;
    }
}
