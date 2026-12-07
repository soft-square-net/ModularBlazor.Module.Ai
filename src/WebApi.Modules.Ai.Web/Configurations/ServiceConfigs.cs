using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Modules.Ai.Infrastructure;
using soft.square.net.WebApi.Contracts.Keywords;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Analysis;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Media;
using soft.square.net.WebApi.Modules.Ai.UseCases.SeoDefaults;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.Web.Configurations;

public static class ServiceConfigs
{
    /// <summary>
    /// Everything the module registers, in the module's own container (never the host's): settings, infrastructure,
    /// the router and the job starter (shared by the use cases), the capabilities (one per <c>Capabilities</c> key the
    /// version can do), the keyword suggester the manifest declares (with the caller of the request that asks it, and the
    /// jobs it waits for), and the mediator with every handler.
    /// </summary>
    public static IServiceCollection AddServiceConfigs(this IServiceCollection services, IConfiguration settings)
    {
        services.Configure<AiOptions>(settings.GetSection("Ai"));
        services.AddInfrastructureServices();

        services.AddScoped<AiRouter>();
        services.AddScoped<IAdapterModelSelector, AdapterModelSelector>();
        services.AddScoped<JobStarter>();
        services.AddScoped<IAiCapability, SeoCapability>();
        services.AddScoped<IAiCapability, KeywordsCapability>();
        services.AddScoped<IAiCapability, FormatCapability>();
        services.AddScoped<IAiCapability, MediaCapability>();
        services.AddScoped<IAiCapability, SeoDefaultsCapability>();
        services.AddScoped<IAiCapability, ComposeCapability>();
        services.AddScoped<IAiCapability, AnalyzeCapability>();
        services.AddScoped<IFormatExamples, TenantFormatExamples>();
        services.AddScoped<IFeedbackExamples, TenantFeedbackExamples>();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentCaller, HttpCurrentCaller>();
        services.AddSingleton<AiKeywordRuns>();
        services.AddScoped<IKeywordSuggester, AiKeywordSuggester>();

        services.AddMediatorSourceGen();
        return services;
    }
}
