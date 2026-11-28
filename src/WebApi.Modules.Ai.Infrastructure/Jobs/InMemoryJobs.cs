using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;

/// <summary>
/// The jobs of this replica, in memory. A job finished more than <c>Ai:JobRetentionMinutes</c> ago is gone (its result
/// was read, or never will be); a job that never finishes is dropped after an hour. Singleton in the module's container,
/// so it is released with the module.
/// </summary>
public sealed class InMemoryJobStore(IOptions<AiOptions> options, TimeProvider clock) : IAiJobStore
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);
    private readonly ConcurrentDictionary<string, AiJob> _jobs = new(StringComparer.Ordinal);
    private long _adds;

    public int Count => _jobs.Count;

    public void Add(AiJob job)
    {
        _jobs[job.Id] = job;
        if (Interlocked.Increment(ref _adds) % 32 == 0) Sweep();
    }

    public AiJob? Find(string id)
    {
        if (!_jobs.TryGetValue(id, out var job)) return null;
        if (!Expired(job, clock.GetUtcNow())) return job;
        _jobs.TryRemove(id, out _);
        return null;
    }

    public void Sweep()
    {
        var now = clock.GetUtcNow();
        foreach (var (id, job) in _jobs)
            if (Expired(job, now))
                _jobs.TryRemove(id, out _);
    }

    private bool Expired(AiJob job, DateTimeOffset now) =>
        now - job.CreatedAt > MaxAge
        || (job.FinishedAt is { } finished && now - finished > TimeSpan.FromMinutes(Math.Max(1, options.Value.JobRetentionMinutes)));
}

/// <summary>
/// The jobs waiting for the runner: a bounded channel (<c>Ai:MaxQueuedJobs</c>). <see cref="TryEnqueue"/> refuses when
/// it is full, so a busy GPU answers 429 at once instead of letting requests pile up.
/// </summary>
public sealed class ChannelJobQueue : IAiJobQueue
{
    private readonly Channel<AiJobWork> _channel;

    public ChannelJobQueue(IOptions<AiOptions> options) =>
        _channel = Channel.CreateBounded<AiJobWork>(new BoundedChannelOptions(Math.Max(1, options.Value.MaxQueuedJobs))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });

    public ChannelReader<AiJobWork> Reader => _channel.Reader;

    public bool TryEnqueue(AiJobWork work) => _channel.Writer.TryWrite(work);
}
