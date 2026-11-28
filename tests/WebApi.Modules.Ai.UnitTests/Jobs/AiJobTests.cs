using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Jobs;

public sealed class AiJobTests
{
    private static AiJob Job() => new("j1", "acme", "u1", "seo",
        new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:8b", false, null, null), TestClock.Start);

    [Fact]
    public void Only_its_user_in_its_tenant_owns_a_job()
    {
        var job = Job();
        job.IsOwnedBy("acme", "u1").ShouldBeTrue();
        job.IsOwnedBy("acme", "u2").ShouldBeFalse();
        job.IsOwnedBy("other", "u1").ShouldBeFalse();
        job.IsOwnedBy("acme", null).ShouldBeFalse();
    }

    [Fact]
    public void Chunks_are_numbered_and_read_back_after_a_sequence_number()
    {
        var job = Job();
        job.AddChunk("a").ShouldBe(1);
        job.AddChunk("b").ShouldBe(2);
        job.AddChunk("c").ShouldBe(3);

        var (chunks, last) = job.ChunksAfter(1);
        chunks.ShouldBe(["b", "c"]);
        last.ShouldBe(3);
        job.ChunksAfter(3).Chunks.ShouldBeEmpty();
    }

    [Fact]
    public void A_finished_job_keeps_its_result_and_cannot_be_cancelled()
    {
        var job = Job();
        job.Start();
        job.Complete(new AiJobResult([], [], "ollama:qwen3:8b", null), TestClock.Start);

        job.Status.ShouldBe(JobStatuses.Done);
        job.Result.ShouldNotBeNull();
        job.Cancel(TestClock.Start).ShouldBeFalse();
        job.Status.ShouldBe(JobStatuses.Done);
    }

    [Fact]
    public void Cancelling_a_running_job_signals_its_token()
    {
        var job = Job();
        job.Start();

        job.Cancel(TestClock.Start).ShouldBeTrue();

        job.Status.ShouldBe(JobStatuses.Cancelled);
        job.Cancellation.IsCancellationRequested.ShouldBeTrue();
        JobStatuses.IsFinished(job.Status).ShouldBeTrue();
    }
}
