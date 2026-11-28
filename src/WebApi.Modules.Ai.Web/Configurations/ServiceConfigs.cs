using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Modules.Ai.Infrastructure;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.Web.Configurations;

public static class ServiceConfigs
{
    /// <summary>
    /// Everything the module registers, in the module's own container (never the host's): settings, infrastructure,
    /// the router and the job starter (shared by the use cases), the capabilities (one per <c>Capabilities</c> key the
    /// version can do), and the mediator with every handler.
    /// </summary>
    public static IServiceCollection AddServiceConfigs(this IServiceCollection services, IConfiguration settings)
    {
        services.Configure<AiOptions>(settings.GetSection("Ai"));
        services.AddInfrastructureServices();

        services.AddScoped<AiRouter>();
        services.AddScoped<JobStarter>();
        services.AddScoped<IAiCapability, SeoCapability>();

        services.AddMediatorSourceGen();
        return services;
    }
}
