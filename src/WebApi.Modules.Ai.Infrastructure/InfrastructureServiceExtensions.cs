using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure;

public static class InfrastructureServiceExtensions
{
    /// <summary>
    /// The module's data access, in the module's own container: the tenant DbContext, and through it
    /// <c>IRepository&lt;T&gt;</c> / <c>IReadRepository&lt;T&gt;</c> for every aggregate root (Note) and the
    /// domain event dispatcher. The connection comes from the tenant, so there is no connection string here.
    /// <para>Integration events: <c>IIntegrationEvents</c> (publish through the outbox), the after-commit sender, the
    /// outbox sweeper and the inbox the host delivers subscribed events to. All in the module's container, so they stop
    /// with the module.</para>
    /// </summary>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)
    {
        services.AddTenantDbContext<AiDbContext>();
        services.AddIntegrationEvents<AiDbContext>(o => o.Source = "ai");
        return services;
    }
}
