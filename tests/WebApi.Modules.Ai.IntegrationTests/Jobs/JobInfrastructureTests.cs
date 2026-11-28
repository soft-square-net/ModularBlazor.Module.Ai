using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Jobs;

public sealed class PriorityModelGateTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Callers_beyond_the_capacity_wait_and_the_most_urgent_goes_first()
    {
        var gate = new PriorityModelGate(capacity: 1);
        var holder = await gate.EnterAsync(ModelPriority.Interactive, default);

        var order = new List<ModelPriority>();
        async Task Enter(ModelPriority priority)
        {
            await using var slot = await gate.EnterAsync(priority, default);
            lock (order) order.Add(priority);
        }

        var background = Enter(ModelPriority.Background);
        var structured = Enter(ModelPriority.Structured);
        var interactive = Enter(ModelPriority.Interactive);
        gate.Waiting.ShouldBe(3);

        await holder.DisposeAsync();
        await Task.WhenAll(background, structured, interactive).WaitAsync(Wait);

        order.ShouldBe([ModelPriority.Interactive, ModelPriority.Structured, ModelPriority.Background]);
        gate.Inside.ShouldBe(0);
    }

    [Fact]
    public async Task A_cancelled_waiter_leaves_the_queue()
    {
        var gate = new PriorityModelGate(capacity: 1);
        await using var holder = await gate.EnterAsync(ModelPriority.Interactive, default);
        using var cancel = new CancellationTokenSource();

        var waiting = gate.EnterAsync(ModelPriority.Background, cancel.Token).AsTask();
        gate.Waiting.ShouldBe(1);
        await cancel.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => waiting.WaitAsync(Wait));
        gate.Waiting.ShouldBe(0);
    }
}

public sealed class InMemoryJobStoreTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_finished_job_is_kept_for_the_retention_time_only()
    {
        var clock = new Clock();
        var store = new InMemoryJobStore(Options.Create(new AiOptions { JobRetentionMinutes = 10 }), clock);
        var job = new AiJob("j1", "acme", "u1", "seo", new RouteDecision("ollama", null, "http://o", "m", false, null, null), clock.Now);
        store.Add(job);
        job.Complete(new AiJobResult([], [], "ollama:m", null), clock.Now);

        clock.Now += TimeSpan.FromMinutes(9);
        store.Find("j1").ShouldBe(job);
        clock.Now += TimeSpan.FromMinutes(2);
        store.Find("j1").ShouldBeNull();
    }

    [Fact]
    public void The_queue_refuses_work_when_it_is_full()
    {
        var queue = new ChannelJobQueue(Options.Create(new AiOptions { MaxQueuedJobs = 1 }));
        var job = new AiJob("j1", "acme", "u1", "seo", new RouteDecision("ollama", null, "http://o", "m", false, null, null), DateTimeOffset.UtcNow);
        var work = new AiJobWork(job, default, new CallerCredentials(null, "acme"));

        queue.TryEnqueue(work).ShouldBeTrue();
        queue.TryEnqueue(work).ShouldBeFalse();
    }
}
