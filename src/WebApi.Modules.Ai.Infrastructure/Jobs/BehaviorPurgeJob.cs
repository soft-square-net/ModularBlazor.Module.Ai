using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;

/// <summary>
/// The tenants whose database the module has migrated on this replica (registered after the migrations), so the purge job never
/// queries a tenant whose tables are not there yet.
/// </summary>
public sealed class BehaviorPurgeTenants : ITenantInitializer
{
    private readonly ConcurrentDictionary<string, bool> _ready = new(StringComparer.OrdinalIgnoreCase);

    public Task InitializeAsync(TenantInfo tenant, CancellationToken ct)
    {
        _ready[tenant.Id] = true;
        return Task.CompletedTask;
    }

    public bool IsReady(string tenantId) => _ready.ContainsKey(tenantId);
}

/// <summary>
/// The behavior purge job (a hosted service of the module's container, stopped on unload): at start and then every
/// <see cref="AiOptions.BehaviorPurgeIntervalMinutes"/>, for every active tenant the module serves, it deletes the behavior events
/// past <c>Ai:BehaviorRetentionDays</c> (<see cref="PurgeBehaviorHandler"/>), so events expire even in a tenant where nobody records
/// any more. Deleting is idempotent, so replicas running it at the same time do no harm. A tenant that fails is logged and tried at
/// the next run.
/// </summary>
public sealed class BehaviorPurgeJob(IServiceProvider services, ITenantDirectory tenants, BehaviorPurgeTenants ready, IOptions<AiOptions> options,
    ILogger<BehaviorPurgeJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = options.Value.BehaviorPurgeIntervalMinutes > 0 ? options.Value.BehaviorPurgeIntervalMinutes : 360;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
        try
        {
            do await RunOnceAsync(stoppingToken);
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>One pass over the tenants; returns how many events were deleted.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var deleted = 0;
        foreach (var tenant in tenants.All.Where(t => t.IsActive && ready.IsReady(t.Id)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var scope = services.CreateTenantScope(tenant.Id);
                var purge = ActivatorUtilities.CreateInstance<PurgeBehaviorHandler>(scope.ServiceProvider);
                var result = await purge.Handle(new PurgeBehaviorCommand(), ct);
                if (result.IsSuccess && result.Value > 0)
                {
                    deleted += result.Value;
                    log.LogInformation("Purged {Count} expired behavior events of tenant {Tenant}.", result.Value, tenant.Id);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Purging the behavior events of tenant {Tenant} failed; trying again at the next run.", tenant.Id);
            }
        }

        return deleted;
    }
}
