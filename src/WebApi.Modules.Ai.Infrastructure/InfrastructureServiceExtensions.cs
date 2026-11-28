using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Security;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure;

public static class InfrastructureServiceExtensions
{
    /// <summary>
    /// The module's infrastructure, in the module's own container (never the host's), so all of it stops and unloads
    /// with the module:
    /// <list type="bullet">
    /// <item>the tenant DbContext, and through it <c>IRepository&lt;T&gt;</c> for providers, settings and usage;</item>
    /// <item>the model clients (<see cref="ChatClientFactory"/>, over the named HttpClient <c>ai-models</c>) and the
    /// API-key protector (over the host's Data Protection);</item>
    /// <item>the GPU gate, the job store and queue (singletons: one per replica), and the job runner (a hosted service);</item>
    /// <item>the calls to Content and DynamicFields, as the caller.</item>
    /// </list>
    /// </summary>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)
    {
        services.AddTenantDbContext<AiDbContext>();

        services.AddHttpClient(ChatClientFactory.HttpClientName);
        services.AddSingleton<IChatClientFactory, ChatClientFactory>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();

        services.AddSingleton<IModelGate, PriorityModelGate>();
        services.AddSingleton<IAiJobStore, InMemoryJobStore>();
        services.AddSingleton<ChannelJobQueue>();
        services.AddSingleton<IAiJobQueue>(sp => sp.GetRequiredService<ChannelJobQueue>());
        services.AddHostedService<AiJobRunner>();

        services.AddHttpClient<IPostReader, ContentPostReader>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient<IFieldCatalog, DynamicFieldsCatalog>(client => client.Timeout = TimeSpan.FromSeconds(15));
        return services;
    }
}
