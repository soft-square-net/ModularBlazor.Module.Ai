using System.Text.Json;
using soft.square.net.WebApi.Contracts.Tenancy;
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

    /// <summary>The same, giving the job itself (for callers in process that wait for <see cref="AiJob.Finished"/>).</summary>
    public async Task<Result<AiJob>> StartJobAsync(string capability, object request, CallerCredentials caller, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } userId) return Result<AiJob>.Unauthorized();
        if (tenant.TenantId is not { } tenantId) return Result<AiJob>.Forbidden("The assistant works inside a tenant.");

        var route = await router.RouteAsync(capability, ct);
        if (!route.IsSuccess) return route.FailAs<RouteDecision, AiJob>();

        var job = new AiJob(Guid.NewGuid().ToString("N"), tenantId, userId, capability, route.Value, clock.GetUtcNow());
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
