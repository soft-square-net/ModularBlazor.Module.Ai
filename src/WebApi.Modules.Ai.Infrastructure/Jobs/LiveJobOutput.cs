using System.Text;
using System.Text.Json;
using soft.square.net.WebApi.Contracts.Live;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;

/// <summary>The live messages of jobs, on the user's own topic <c>user:{id}</c> (only that user may subscribe to it).</summary>
public static class AiLiveMessages
{
    /// <summary>Text streamed by a job: <c>{ jobId, seq, text }</c>; <c>seq</c> is the chunk's number in the job (catch up with <c>?after=</c>). The topic sequence is not used: the topic is shared by all jobs.</summary>
    public const string Chunk = "ai.chunk";

    /// <summary>A job ended: <c>{ jobId, status }</c> (<c>done</c> or <c>cancelled</c>); read the result from <c>/jobs/{id}/result</c>.</summary>
    public const string Done = "ai.done";

    /// <summary>A job failed: <c>{ jobId, error }</c>.</summary>
    public const string Failed = "ai.failed";
}

/// <summary>
/// <see cref="IJobOutput"/> that batches: text is collected and sent every <c>Ai:ChunkIntervalMs</c> as one chunk (a
/// numbered entry of the job, then a live message), not once per token, so a stream costs a few messages a second on the
/// live hub's fan-out. Live messages are best effort; a browser that missed some reads them back from the job.
/// </summary>
public sealed class LiveJobOutput : IJobOutput, IAsyncDisposable
{
    private readonly AiJob _job;
    private readonly ILiveNotifier _live;
    private readonly Lock _lock = new();
    private readonly StringBuilder _pending = new();
    private readonly PeriodicTimer _timer;
    private readonly Task _pump;
    private readonly CancellationTokenSource _stop = new();

    public LiveJobOutput(AiJob job, ILiveNotifier live, TimeSpan interval)
    {
        _job = job;
        _live = live;
        _timer = new PeriodicTimer(interval < TimeSpan.FromMilliseconds(20) ? TimeSpan.FromMilliseconds(20) : interval);
        _pump = PumpAsync();
    }

    public void Append(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (_lock) _pending.Append(text);
    }

    /// <summary>Sends what is pending now (the end of a job: the last text goes before <c>ai.done</c>).</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        string text;
        lock (_lock)
        {
            if (_pending.Length == 0) return;
            text = _pending.ToString();
            _pending.Clear();
        }

        var sequence = _job.AddChunk(text);
        try
        {
            // The chunk's number goes in the payload, not as the topic's sequence: user:{id} is shared by every job
            // (and other modules), and the live channel drops a sequence it has already seen on a topic, so a second
            // job's chunks 1, 2, ... would be lost. The panel orders chunks per job and catches up with ?after=seq.
            await _live.PublishAsync(LiveTopics.User(_job.UserId), AiLiveMessages.Chunk,
                JsonSerializer.SerializeToElement(new { jobId = _job.Id, seq = sequence, text }), null, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Best effort: the chunk is in the job, and the browser catches up from there.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _timer.Dispose();
        try { await _pump; } catch (OperationCanceledException) { }
        _stop.Dispose();
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _timer.WaitForNextTickAsync(_stop.Token)) await FlushAsync(_stop.Token);
        }
        catch (OperationCanceledException) { }
    }
}
