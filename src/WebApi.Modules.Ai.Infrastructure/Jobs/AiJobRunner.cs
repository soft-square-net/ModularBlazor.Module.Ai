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
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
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
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping, job.Cancellation);
        cancel.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, options.Value.CallTimeoutSeconds)));
        var ct = cancel.Token;

        await using var scope = services.CreateTenantScope(job.TenantId);
        var live = scope.ServiceProvider.GetRequiredService<ILiveNotifier>();
        try
        {
            var capability = scope.ServiceProvider.GetServices<IAiCapability>().FirstOrDefault(c => c.Key == job.Capability)
                             ?? throw new CapabilityException($"The assistant cannot do '{job.Capability}' in this version.");

            var served = job.Route;
            var note = job.Route.Note;
            var escalated = false;
            var result = await AttemptAsync(job, work, capability, served, job.Trigger, live, ct);

            // One external try, only when the router agrees (policy local-then-external, lock off, provider, region, budget) and the
            // caller holds ai.escalate (job.MayEscalate); a refusal or a failure leaves the local answer, with the reason in the note.
            if (result.Invalid && job.MayEscalate && !served.External)
            {
                var router = scope.ServiceProvider.GetRequiredService<AiRouter>();
                var route = await router.EscalationAsync(job.Capability, ct);
                if (route.IsSuccess)
                {
                    try
                    {
                        var second = await AttemptAsync(job, work, capability, route.Value, UsageTriggers.Escalation, live, ct);
                        result = second;
                        served = route.Value;
                        escalated = true;
                        note = $"Escalated to {route.Value.ServedBy} after the local answer failed validation.";
                    }
                    catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        log.LogWarning(e, "The external try of AI job {JobId} ({Capability}) failed; the local answer stays", job.Id, job.Capability);
                        note = "The external try failed; this is the local answer.";
                    }
                }
                else note = $"Not escalated: {route.Errors.FirstOrDefault() ?? "refused"}";
            }

            job.Complete(new AiJobResult(result.Patches, result.Issues, served.ServedBy, note, escalated, served.External) { Context = result.Context },
                clock.GetUtcNow());
            await PublishAsync(live, job, AiLiveMessages.Done, new { jobId = job.Id, status = job.Status });
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested || stopping.IsCancellationRequested)
        {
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
    }

    /// <summary>
    /// One run of the capability on one route: waits at the GPU gate (local routes only), streams the text to the caller, and
    /// records the usage of this attempt (tokens, time, cost and why, never the text) whatever its end.
    /// </summary>
    private async Task<CapabilityOutcome> AttemptAsync(AiJob job, AiJobWork work, IAiCapability capability, RouteDecision route, string trigger,
        ILiveNotifier live, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var usage = new UsageTally();
        var outcome = UsageOutcomes.Failed;
        try
        {
            await using (route.External ? null : await gate.EnterAsync(capability.Priority, ct))
            {
                job.Start();
                await using var output = new LiveJobOutput(job, live, TimeSpan.FromMilliseconds(options.Value.ChunkIntervalMs));
                if (trigger == UsageTriggers.Escalation) output.Append(Environment.NewLine);
                using var chat = clients.Create(route, job.TenantId);
                var result = await capability.RunAsync(new CapabilityRun(job, work.Request, work.Caller, chat, output, usage), ct);
                await output.FlushAsync(ct);
                outcome = result.Invalid ? UsageOutcomes.Invalid : UsageOutcomes.Ok;
                return result;
            }
        }
        catch (OperationCanceledException)
        {
            outcome = UsageOutcomes.Cancelled;
            throw;
        }
        finally
        {
            await RecordAsync(job, route, trigger, usage, outcome, Stopwatch.GetElapsedTime(started));
        }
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
    private async Task RecordAsync(AiJob job, RouteDecision route, string trigger, UsageTally usage, string outcome, TimeSpan duration)
    {
        try
        {
            await using var scope = services.CreateTenantScope(job.TenantId);
            var records = scope.ServiceProvider.GetRequiredService<IRepository<AiUsageRecord>>();
            await records.AddAsync(AiUsageRecord.Create(job.UserId, job.Capability, route.Kind, route.ProviderId, route.Model, route.External,
                usage.InputTokens, usage.OutputTokens, duration, outcome, clock.GetUtcNow(),
                route.CostOf(usage.InputTokens, usage.OutputTokens), route.Currency, trigger), CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "The usage of AI job {JobId} was not recorded", job.Id);
        }
    }
}
