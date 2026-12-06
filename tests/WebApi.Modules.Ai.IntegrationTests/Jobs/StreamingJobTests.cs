using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Live;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Jobs;

/// <summary>
/// A compose job end to end inside the module's own pieces: the capability writing to the real <see cref="LiveJobOutput"/> on a fake
/// live hub. It shows the stream's rules: the first chunk goes out within one batch interval, the chunk number travels in the payload
/// and never as the topic sequence, a client that missed chunks catches up with <c>?after=</c>, and cancelling stops the model.
/// </summary>
public sealed class StreamingJobTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(120);

    private static AiJob NewJob() => new("job1", "acme", "u1", Capabilities.Compose,
        new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:4b", false, null, null), DateTimeOffset.UtcNow);

    private static ComposeCapability Capability() => new(new FixedPost(), new FixedValue(), new NoPassages(), Options.Create(new AiOptions()));

    private static CapabilityRun Run(AiJob job, IChatClient chat, LiveJobOutput output) => new(job,
        JsonSerializer.SerializeToElement(new ComposeRequest(7, "prop:summary", null, "compose", "en"), JsonSerializerOptions.Web),
        new CallerCredentials("Bearer t", "acme"), chat, output, new UsageTally());

    [Fact]
    public async Task The_first_chunk_goes_out_within_one_batch_interval_with_its_number_in_the_payload()
    {
        var job = NewJob();
        var hub = new Hub();
        await using var output = new LiveJobOutput(job, hub, Interval);
        var clock = Stopwatch.StartNew();

        output.Append("Heavy ");
        var first = await hub.Next.WaitAsync(TimeSpan.FromSeconds(2));
        var elapsed = clock.Elapsed;
        output.Append("rain.");
        await output.FlushAsync(CancellationToken.None);

        elapsed.ShouldBeLessThan(TimeSpan.FromMilliseconds(1000)); // far inside the 1.5 s the editor waits for the first words
        first.Topic.ShouldBe(LiveTopics.User("u1"));
        first.Type.ShouldBe("ai.chunk");
        first.Sequence.ShouldBeNull(); // user:{id} is shared by all jobs: the chunk number is not the topic's sequence
        first.Payload.GetProperty("jobId").GetString().ShouldBe("job1");
        first.Payload.GetProperty("seq").GetInt32().ShouldBe(1);
        first.Payload.GetProperty("text").GetString().ShouldBe("Heavy ");
        hub.Sent[^1].Payload.GetProperty("seq").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task A_stream_is_batched_not_sent_per_piece_and_a_late_client_catches_up_with_after()
    {
        var job = NewJob();
        var hub = new Hub();
        await using (var output = new LiveJobOutput(job, hub, TimeSpan.FromMilliseconds(80)))
        {
            var chat = new Pieces(Enumerable.Range(0, 40).Select(i => $"w{i} ").ToArray());
            await Capability().RunAsync(Run(job, chat, output), CancellationToken.None);
            await output.FlushAsync(CancellationToken.None);
        }

        var chunks = hub.Sent.Count;
        chunks.ShouldBeLessThan(40);
        hub.Sent.Select(m => m.Payload.GetProperty("seq").GetInt32()).ShouldBe(Enumerable.Range(1, chunks));

        // The browser got chunks 1 and 2 only (it was away after that): after=2 gives the rest, in order, nothing twice.
        var (missed, last) = job.ChunksAfter(2);
        last.ShouldBe(chunks);
        string.Concat(job.ChunksAfter(0).Chunks).ShouldBe(string.Concat(Enumerable.Range(0, 40).Select(i => $"w{i} ")));
        missed.Count.ShouldBe(chunks - 2);
        job.ChunksAfter(chunks).Chunks.ShouldBeEmpty();
        job.ChunksAfter(999).Chunks.ShouldBeEmpty();
    }

    [Fact]
    public async Task Cancelling_the_job_stops_the_model_and_the_job_ends_cancelled_with_what_was_streamed_kept()
    {
        var job = NewJob();
        var hub = new Hub();
        var chat = new Endless();
        await using var output = new LiveJobOutput(job, hub, Interval);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation);

        job.Start();
        var running = Capability().RunAsync(Run(job, chat, output), linked.Token);
        await chat.FirstPiece.Task.WaitAsync(TimeSpan.FromSeconds(5));
        job.Cancel(DateTimeOffset.UtcNow).ShouldBeTrue();

        await Should.ThrowAsync<OperationCanceledException>(running.WaitAsync(TimeSpan.FromSeconds(5)));
        await output.FlushAsync(CancellationToken.None);
        job.Status.ShouldBe(JobStatuses.Cancelled);
        string.Concat(job.ChunksAfter(0).Chunks).ShouldBe("First words ");
        job.Finished.IsCompleted.ShouldBeTrue();
    }

    private sealed record Message(string Topic, string Type, JsonElement Payload, long? Sequence);

    private sealed class Hub : ILiveNotifier
    {
        private readonly object _lock = new();
        private TaskCompletionSource<Message> _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<Message> Sent { get; } = [];
        public Task<Message> Next => _next.Task;

        public Task PublishAsync(string topic, string type, JsonElement? payload = null, long? sequence = null, CancellationToken ct = default)
        {
            var message = new Message(topic, type, payload!.Value.Clone(), sequence);
            lock (_lock)
            {
                Sent.Add(message);
                _next.TrySetResult(message);
            }
            return Task.CompletedTask;
        }

        public Task PublishToUnitAsync(string unitPath, string type, JsonElement? payload = null, long? sequence = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FixedPost : IPostReader
    {
        public Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct) => Task.FromResult<PostForAi?>(
            new PostForAi(7, 4, "Floods", "post.news", 2, JsonSerializer.SerializeToElement(new { }), JsonSerializer.SerializeToElement(new { }), ["Rain fell."]));
    }

    private sealed class FixedValue : IComposeValues
    {
        public Task<ComposeTargets> ReadAsync(int postId, string part, string? key, CallerCredentials caller, CancellationToken ct) =>
            Task.FromResult(new ComposeTargets([new ComposeValue(7, "prop:summary", "summary", "Summary", false, false, null, "", 4, RichLevel.Full, "Floods",
                JsonSerializer.SerializeToElement(new { }), JsonSerializer.SerializeToElement(new { }), 2)]));

        public Task<ComposeSaved> SaveAsync(ComposeValue value, string text, CallerCredentials caller, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class NoPassages : IGroundingSource
    {
        public Task<IReadOnlyList<GroundingPassage>> PassagesAsync(GroundingQuery query, CallerCredentials caller, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<GroundingPassage>>([]);
    }

    private sealed class Pieces(params string[] pieces) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            // The compose answer is {"text": "..."}: the words are read out of the JSON as they arrive.
            for (var i = 0; i < pieces.Length; i++)
            {
                await Task.Delay(8, cancellationToken); // a model writes a few words every few milliseconds
                yield return new ChatResponseUpdate(ChatRole.Assistant, (i == 0 ? """{"text":" """.Trim() : "") + pieces[i] + (i == pieces.Length - 1 ? "\"}" : ""));
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class Endless : IChatClient
    {
        public TaskCompletionSource FirstPiece { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, """{"text":"First words """);
            FirstPiece.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }
}
