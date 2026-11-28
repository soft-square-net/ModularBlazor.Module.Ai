using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Live;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;
using soft.square.net.WebApi.SharedKernel;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;

/// <summary>
/// Runs the queued jobs, each in a tenant scope of the module's container:
/// <list type="number">
/// <item>waits at the GPU gate with the capability's priority (local routes only);</item>
/// <item>runs the capability with the route's chat client, its streamed text going to the user's live topic in batches;</item>
/// <item>stores the result in the job, sends <c>ai.done</c> (or <c>ai.failed</c>), and records the usage (tokens, time,
/// outcome; never the text).</item>
/// </list>
/// A hosted service of the module's container: it starts and stops with the module, and on stop cancels the jobs it runs.
/// Errors reach the user as a short message (the job's error); details go to the log only.
/// </summary>
public sealed class AiJobRunner(ChannelJobQueue queue, IServiceProvider services, IModelGate gate, IChatClientFactory clients,
    IOptions<AiOptions> options, TimeProvider clock, ILogger<AiJobRunner> log) : BackgroundService
{
    private readonly ConcurrentDictionary<string, Task> _running = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var work in queue.Reader.ReadAllAsync(stoppingToken))
            {
                var task = RunAsync(work, stoppingToken);
                _running[work.Job.Id] = task;
                _ = task.ContinueWith(_ => _running.TryRemove(work.Job.Id, out var __), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }

        await Task.WhenAll(_running.Values);
    }

    private async Task RunAsync(AiJobWork work, CancellationToken stopping)
    {
        await Task.Yield();
        var job = work.Job;
        var started = Stopwatch.GetTimestamp();
        var usage = new UsageTally();
        var outcome = UsageOutcomes.Failed;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping, job.Cancellation);
        cancel.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, options.Value.CallTimeoutSeconds)));
        var ct = cancel.Token;

        await using var scope = services.CreateTenantScope(job.TenantId);
        var live = scope.ServiceProvider.GetRequiredService<ILiveNotifier>();
        try
        {
            var capability = scope.ServiceProvider.GetServices<IAiCapability>().FirstOrDefault(c => c.Key == job.Capability)
                             ?? throw new CapabilityException($"The assistant cannot do '{job.Capability}' in this version.");
            await using (job.Route.External ? null : await gate.EnterAsync(capability.Priority, ct))
            {
                job.Start();
                await using var output = new LiveJobOutput(job, live, TimeSpan.FromMilliseconds(options.Value.ChunkIntervalMs));
                using var chat = clients.Create(job.Route, job.TenantId);
                var result = await capability.RunAsync(new CapabilityRun(job, work.Request, work.Caller, chat, output, usage), ct);
                await output.FlushAsync(ct);
                outcome = result.Invalid ? UsageOutcomes.Invalid : UsageOutcomes.Ok;
                job.Complete(new AiJobResult(result.Patches, result.Issues, job.Route.ServedBy, job.Route.Note), clock.GetUtcNow());
            }

            await PublishAsync(live, job, AiLiveMessages.Done, new { jobId = job.Id, status = job.Status });
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested || stopping.IsCancellationRequested)
        {
            outcome = UsageOutcomes.Cancelled;
            job.Cancel(clock.GetUtcNow());
            await PublishAsync(live, job, AiLiveMessages.Done, new { jobId = job.Id, status = JobStatuses.Cancelled });
        }
        catch (Exception e)
        {
            var message = e switch
            {
                CapabilityException or ModuleUnavailableException => e.Message,
                OperationCanceledException => "The model did not answer in time.",
                HttpRequestException => "The model server could not be reached.",
                _ => "The assistant failed; the error is in the server log."
            };
            if (e is not CapabilityException) log.LogWarning(e, "AI job {JobId} ({Capability}) failed", job.Id, job.Capability);
            job.Fail(message, clock.GetUtcNow());
            await PublishAsync(live, job, AiLiveMessages.Failed, new { jobId = job.Id, error = message });
        }

        await RecordAsync(job, usage, outcome, Stopwatch.GetElapsedTime(started));
    }

    private async Task PublishAsync(ILiveNotifier live, AiJob job, string type, object payload)
    {
        try
        {
            await live.PublishAsync(LiveTopics.User(job.UserId), type, JsonSerializer.SerializeToElement(payload), null, CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogDebug(e, "Live message {Type} for AI job {JobId} was not sent; the browser reads the job instead", type, job.Id);
        }
    }

    /// <summary>The usage record, in a scope of its own (the job's scope may be the one that failed).</summary>
    private async Task RecordAsync(AiJob job, UsageTally usage, string outcome, TimeSpan duration)
    {
        try
        {
            await using var scope = services.CreateTenantScope(job.TenantId);
            var records = scope.ServiceProvider.GetRequiredService<IRepository<AiUsageRecord>>();
            await records.AddAsync(AiUsageRecord.Create(job.UserId, job.Capability, job.Route.Kind, job.Route.ProviderId, job.Route.Model,
                job.Route.External, usage.InputTokens, usage.OutputTokens, duration, outcome, clock.GetUtcNow()), CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "The usage of AI job {JobId} was not recorded", job.Id);
        }
    }
}
