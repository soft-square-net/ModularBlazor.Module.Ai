using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;

/// <summary>The states of a job.</summary>
public static class JobStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";

    public static bool IsFinished(string status) => status is Done or Failed or Cancelled;
}

/// <summary>What a finished job produced: the suggestions, the issues left, and what served it.</summary>
/// <param name="Patches">The suggestions.</param>
/// <param name="Issues">What is still wrong with them.</param>
/// <param name="ServedBy">What served them, e.g. <c>ollama:qwen3:8b</c> or <c>openai:gpt-4.1</c>.</param>
/// <param name="Note">Why the route differs from the policy, or how the job escalated (never a secret).</param>
/// <param name="Escalated">A local answer failed validation and one external try replaced it (<c>local-then-external</c>).</param>
/// <param name="External">An external provider served the suggestions (a Deep review, an escalation, or an external policy).</param>
public sealed record AiJobResult(IReadOnlyList<SuggestionPatch> Patches, IReadOnlyList<AiIssue> Issues, string ServedBy, string? Note,
    bool Escalated = false, bool External = false)
{
    /// <summary>What feedback needs about the input (a summary and a hash, never the whole text); kept on the replica, not sent to clients.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FeedbackContext? Context { get; init; }
}

/// <summary>
/// What a capability tells the job about its input, for feedback and few-shot examples: the kind of post, the culture, a bounded
/// summary (the title and the start of the text), a hash of the whole input, and the post it was for (so a dataset export can read
/// the whole text again while it is unchanged).
/// </summary>
public sealed record FeedbackContext(string? PostKind, string Culture, string InputSummary, string InputHash, int? PostId = null);

/// <summary>
/// One assistant request while it runs and for a while after (<c>Ai:JobRetentionMinutes</c>): its streamed text in
/// numbered chunks (the live hub's sequence), its status and its result. Kept in memory on the replica that runs it
/// (the Ai pool has one replica: it owns the GPU queue); never stored. Only the user who started it, in the same
/// tenant, can read or cancel it.
/// </summary>
public sealed class AiJob
{
    private readonly Lock _lock = new();
    private readonly List<string> _chunks = [];
    private readonly CancellationTokenSource _cancel = new();
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AiJob(string id, string tenantId, string userId, string capability, RouteDecision route, DateTimeOffset createdAt,
        bool mayEscalate = false, string trigger = Core.UsageAggregate.UsageTriggers.Route)
    {
        MayEscalate = mayEscalate;
        Trigger = trigger;
        Id = id;
        TenantId = tenantId;
        UserId = userId;
        Capability = capability;
        Route = route;
        CreatedAt = createdAt;
    }

    public string Id { get; }
    public string TenantId { get; }
    public string UserId { get; }
    public string Capability { get; }
    public RouteDecision Route { get; }

    /// <summary>
    /// The caller holds <c>ai.escalate</c> and the capability's policy is <c>local-then-external</c>: if the local answer fails
    /// validation after its retry, the runner may ask the router for one external try (which the lock, the budget, the
    /// provider and the region can still refuse).
    /// </summary>
    public bool MayEscalate { get; }

    /// <summary>Why the job's first call happens, see <see cref="Core.UsageAggregate.UsageTriggers"/>.</summary>
    public string Trigger { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string Status { get; private set; } = JobStatuses.Queued;
    public string? Error { get; private set; }
    public AiJobResult? Result { get; private set; }

    /// <summary>
    /// Completes when the job ends, however it ends (done, failed or cancelled); never faults. For callers that wait for
    /// the answer in process (the keyword suggester) instead of following the live messages.
    /// </summary>
    public Task Finished => _finished.Task;

    /// <summary>Cancelled by <see cref="Cancel"/> (the user, or the panel closing).</summary>
    public CancellationToken Cancellation => _cancel.Token;

    public bool IsOwnedBy(string tenantId, string? userId) => TenantId == tenantId && userId is not null && UserId == userId;

    /// <summary>Adds a chunk of streamed text; returns its number (1, 2, ...): the live message's sequence.</summary>
    public int AddChunk(string text)
    {
        lock (_lock)
        {
            _chunks.Add(text);
            return _chunks.Count;
        }
    }

    /// <summary>The chunks after <paramref name="after"/> (0: all), with the number of the last one.</summary>
    public (IReadOnlyList<string> Chunks, int Last) ChunksAfter(int after)
    {
        lock (_lock)
        {
            var from = Math.Clamp(after, 0, _chunks.Count);
            return (_chunks.Skip(from).ToArray(), _chunks.Count);
        }
    }

    public void Start()
    {
        lock (_lock) if (Status == JobStatuses.Queued) Status = JobStatuses.Running;
    }

    public void Complete(AiJobResult result, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (JobStatuses.IsFinished(Status)) return;
            Result = result;
            Status = JobStatuses.Done;
            FinishedAt = now;
        }

        _finished.TrySetResult();
    }

    public void Fail(string error, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (JobStatuses.IsFinished(Status)) return;
            Error = error;
            Status = JobStatuses.Failed;
            FinishedAt = now;
        }

        _finished.TrySetResult();
    }

    /// <summary>Stops the job: the model call is cancelled, and the job ends as cancelled. A finished job stays as it is.</summary>
    public bool Cancel(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (JobStatuses.IsFinished(Status)) return false;
            Status = JobStatuses.Cancelled;
            FinishedAt = now;
        }

        _finished.TrySetResult();
        _cancel.Cancel();
        return true;
    }
}

/// <summary>The jobs of this replica (Infrastructure: in memory, with retention).</summary>
public interface IAiJobStore
{
    void Add(AiJob job);

    /// <summary>The job, when it exists and has not expired (finished more than the retention ago).</summary>
    AiJob? Find(string id);
}

/// <summary>What the runner needs to run a job: the job, the request body and who to call other modules as.</summary>
public sealed record AiJobWork(AiJob Job, JsonElement Request, CallerCredentials Caller);

/// <summary>The queue of jobs waiting for the runner.</summary>
public interface IAiJobQueue
{
    /// <summary>False when the queue is full (<c>Ai:MaxQueuedJobs</c>): the caller answers 429.</summary>
    bool TryEnqueue(AiJobWork work);
}
