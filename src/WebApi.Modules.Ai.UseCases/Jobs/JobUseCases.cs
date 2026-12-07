using System.Text.Json;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;

/// <summary>A started job: its id (to match live messages and read it back), and what will serve it.</summary>
public sealed record JobStarted(string JobId, string Capability, string ServedBy, string? Note);

/// <summary>A job's state and the streamed text after the chunk the caller already has (<see cref="Last"/>: the newest chunk's number).</summary>
public sealed record JobView(string Id, string Capability, string Status, IReadOnlyList<string> Chunks, int Last, string? Error,
    string ServedBy, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);

/// <summary>Creates a job for the caller and queues it; shared by the capabilities' start commands.</summary>
public sealed class JobStarter(AiRouter router, IAiJobStore jobs, IAiJobQueue queue, IAccessScopes access, ITenantContext tenant, TimeProvider clock)
{
    public async Task<Result<JobStarted>> StartAsync(string capability, object request, CallerCredentials caller, CancellationToken ct)
    {
        var started = await StartJobAsync(capability, request, caller, ct);
        if (!started.IsSuccess) return started.FailAs<AiJob, JobStarted>();
        var job = started.Value;
        return new JobStarted(job.Id, capability, job.Route.ServedBy, job.Route.Note);
    }

    /// <summary>
    /// A Deep review: the same job, served by the capability's external provider on purpose. Needs <c>ai.escalate</c>, a policy
    /// that allows an external provider, the local-only lock off, a provider in an allowed region with a key, and budget left;
    /// otherwise it is refused (403) and nothing is served locally instead: the editor asked for an external review, not a local one.
    /// </summary>
    public async Task<Result<JobStarted>> StartDeepReviewAsync(string capability, object request, CallerCredentials caller, CancellationToken ct)
    {
        var started = await StartJobAsync(capability, request, caller, ct, deepReview: true);
        if (!started.IsSuccess) return started.FailAs<AiJob, JobStarted>();
        var job = started.Value;
        return new JobStarted(job.Id, capability, job.Route.ServedBy, job.Route.Note);
    }

    /// <summary>The same, giving the job itself (for callers in process that wait for <see cref="AiJob.Finished"/>).</summary>
    public async Task<Result<AiJob>> StartJobAsync(string capability, object request, CallerCredentials caller, CancellationToken ct, bool deepReview = false)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<AiJob>.Unauthorized();
        if (tenant.TenantId is not { } tenantId) return Result<AiJob>.Forbidden("The assistant works inside a tenant.");

        var mayEscalate = await access.HasPermissionAsync(AiPermissions.Escalate, ct);
        Result<RouteDecision> route;
        if (deepReview)
        {
            if (!mayEscalate) return Result<AiJob>.Forbidden("You may not ask for an external review: it needs the ai.escalate permission.");
            route = await router.EscalationAsync(capability, ct);
        }
        else route = await router.RouteAsync(capability, ct, userId);
        if (!route.IsSuccess) return route.FailAs<RouteDecision, AiJob>();

        var escalates = !deepReview && mayEscalate && !route.Value.External && route.Value.PolicyMode == RoutingMode.LocalThenExternal;
        var job = new AiJob(Guid.NewGuid().ToString("N"), tenantId, userId, capability, route.Value, clock.GetUtcNow(), escalates,
            deepReview ? UsageTriggers.DeepReview : UsageTriggers.Route);
        var body = JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web);
        if (!queue.TryEnqueue(new AiJobWork(job, body, caller with { TenantId = tenantId })))
            return Result<AiJob>.Unavailable("The assistant is busy; try again in a moment.");
        jobs.Add(job);
        return job;
    }
}

/// <summary>GET /jobs/{id}?after=n: the job's state and the chunks after the n-th (to catch up after a gap in the live sequence).</summary>
public sealed record GetJobQuery(string Id, int After) : IQuery<Result<JobView>>;

public sealed class GetJobHandler(IAiJobStore jobs, IAccessScopes access, ITenantContext tenant) : IQueryHandler<GetJobQuery, Result<JobView>>
{
    public ValueTask<Result<JobView>> Handle(GetJobQuery query, CancellationToken ct)
    {
        var job = JobAccess.Find(jobs, query.Id, access, tenant);
        if (job is null) return ValueTask.FromResult(Result<JobView>.NotFound(JobAccess.NotFound(query.Id)));
        var (chunks, last) = job.ChunksAfter(query.After);
        return ValueTask.FromResult(Result<JobView>.Success(new JobView(job.Id, job.Capability, job.Status, chunks, last, job.Error,
            job.Route.ServedBy, job.CreatedAt, job.FinishedAt)));
    }
}

/// <summary>GET /jobs/{id}/result: the suggestions of a finished job (409 while it runs; the job's error when it failed).</summary>
public sealed record GetJobResultQuery(string Id) : IQuery<Result<AiJobResult>>;

public sealed class GetJobResultHandler(IAiJobStore jobs, IAccessScopes access, ITenantContext tenant) : IQueryHandler<GetJobResultQuery, Result<AiJobResult>>
{
    public ValueTask<Result<AiJobResult>> Handle(GetJobResultQuery query, CancellationToken ct)
    {
        var job = JobAccess.Find(jobs, query.Id, access, tenant);
        Result<AiJobResult> result = job switch
        {
            null => Result<AiJobResult>.NotFound(JobAccess.NotFound(query.Id)),
            { Status: JobStatuses.Done, Result: { } done } => done,
            { Status: JobStatuses.Failed } => Result<AiJobResult>.Error(job.Error ?? "The job failed."),
            { Status: JobStatuses.Cancelled } => Result<AiJobResult>.Conflict("The job was cancelled."),
            _ => Result<AiJobResult>.Conflict("The job is still running; wait for ai.done.")
        };
        return ValueTask.FromResult(result);
    }
}

/// <summary>POST /jobs/{id}/cancel: stop a job (a finished one stays as it is).</summary>
public sealed record CancelJobCommand(string Id) : ICommand<Result>;

public sealed class CancelJobHandler(IAiJobStore jobs, IAccessScopes access, ITenantContext tenant, TimeProvider clock) : ICommandHandler<CancelJobCommand, Result>
{
    public ValueTask<Result> Handle(CancelJobCommand command, CancellationToken ct)
    {
        var job = JobAccess.Find(jobs, command.Id, access, tenant);
        if (job is null) return ValueTask.FromResult(Result.NotFound(JobAccess.NotFound(command.Id)));
        job.Cancel(clock.GetUtcNow());
        return ValueTask.FromResult(Result.Success());
    }
}

/// <summary>A job is the caller's own: another user (or tenant) gets 404, as if it did not exist.</summary>
internal static class JobAccess
{
    public static AiJob? Find(IAiJobStore jobs, string id, IAccessScopes access, ITenantContext tenant) =>
        tenant.TenantId is { } tenantId && jobs.Find(id) is { } job && job.IsOwnedBy(tenantId, access.UserId) ? job : null;

    public static string NotFound(string id) => $"Job '{id}' was not found (or has expired).";
}

/// <summary>The capabilities a Deep review may run: the studio's own (a post's SEO values, a block's text, a view's analysis).</summary>
public static class DeepReviewCapabilities
{
    public static IReadOnlyList<string> All { get; } = [Capabilities.Seo, Capabilities.Compose, Capabilities.Analyze];

    public static bool IsSupported(string? capability) => capability is not null && All.Contains(capability, StringComparer.Ordinal);
}

/// <summary>POST /deep-review/{capability}: the capability's own request (same body as its start route), served externally on purpose.</summary>
public sealed record StartDeepReviewCommand(string Capability, System.Text.Json.JsonElement Request, CallerCredentials Caller) : ICommand<Result<JobStarted>>;

public sealed class StartDeepReviewHandler(JobStarter starter) : ICommandHandler<StartDeepReviewCommand, Result<JobStarted>>
{
    public async ValueTask<Result<JobStarted>> Handle(StartDeepReviewCommand command, CancellationToken ct) =>
        !DeepReviewCapabilities.IsSupported(command.Capability)
            ? Result<JobStarted>.Invalid(new ValidationError(nameof(command.Capability), $"A Deep review runs one of: {string.Join(", ", DeepReviewCapabilities.All)}."))
            : await starter.StartDeepReviewAsync(command.Capability, command.Request, command.Caller, ct);
}

/// <summary>Whether a Deep review is possible for one capability now, and if not why (for the panel's button).</summary>
public sealed record DeepReviewAvailability(string Capability, bool Allowed, string? Reason);

/// <summary>GET /deep-review/availability: the answer for each capability a Deep review runs, for the caller.</summary>
public sealed record GetDeepReviewAvailabilityQuery : IQuery<Result<IReadOnlyList<DeepReviewAvailability>>>;

public sealed class GetDeepReviewAvailabilityHandler(AiRouter router, IAccessScopes access)
    : IQueryHandler<GetDeepReviewAvailabilityQuery, Result<IReadOnlyList<DeepReviewAvailability>>>
{
    public async ValueTask<Result<IReadOnlyList<DeepReviewAvailability>>> Handle(GetDeepReviewAvailabilityQuery query, CancellationToken ct)
    {
        var may = await access.HasPermissionAsync(AiPermissions.Escalate, ct);
        var list = new List<DeepReviewAvailability>();
        foreach (var capability in DeepReviewCapabilities.All)
        {
            if (!may) { list.Add(new DeepReviewAvailability(capability, false, "You may not ask for an external review (ai.escalate).")); continue; }
            var route = await router.EscalationAsync(capability, ct);
            list.Add(new DeepReviewAvailability(capability, route.IsSuccess, route.IsSuccess ? null : route.Errors.FirstOrDefault()));
        }

        return list;
    }
}
