using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Security;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.UseCases.Analysis;
using soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Media;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;
using soft.square.net.WebApi.Modules.Ai.UseCases.Shortcuts;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure;

public static class InfrastructureServiceExtensions
{
    /// <summary>
    /// The module's infrastructure, in the module's own container (never the host's), so all of it stops and unloads
    /// with the module:
    /// <list type="bullet">
    /// <item>the tenant DbContext, and through it <c>IRepository&lt;T&gt;</c> for providers, settings and usage;</item>
    /// <item>the module's HTTP handler (<see cref="ModuleHttp"/>, disposed with the container), the model clients
    /// (<see cref="ChatClientFactory"/>) and the API-key protector (over the host's Data Protection);</item>
    /// <item>the GPU gate, the job store and queue (singletons: one per replica), and the job runner (a hosted service);</item>
    /// <item>the calls to Content, DynamicFields (fields, displays), Media and Storage (files) and (optional) Keywords, as the
    /// caller.</item>
    /// </list>
    /// </summary>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)
    {
        services.AddTenantDbContext<AiDbContext>();

        services.AddSingleton<ModuleHttp>();
        services.AddSingleton<IChatClientFactory, ChatClientFactory>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();

        services.AddSingleton<IModelGate, PriorityModelGate>();
        services.AddSingleton<IAiJobStore, InMemoryJobStore>();
        services.AddSingleton<ChannelJobQueue>();
        services.AddSingleton<IAiJobQueue>(sp => sp.GetRequiredService<ChannelJobQueue>());
        services.AddHostedService<AiJobRunner>();

        // The behavior purge job (A5): every tenant's expired events, also where nobody records any more.
        services.AddSingleton<BehaviorPurgeTenants>();
        services.AddSingleton<ITenantInitializer>(sp => sp.GetRequiredService<BehaviorPurgeTenants>()); // after the DbContext's migrations
        services.AddHostedService<BehaviorPurgeJob>();

        var calls = TimeSpan.FromSeconds(15);
        services.AddTransient<IPostReader>(sp => new ContentPostReader(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IFieldCatalog>(sp => new DynamicFieldsCatalog(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IKeywordMatcher>(sp => new KeywordsMatcher(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IConceptLookup>(sp => new KeywordsMatcher(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<ISimilarPosts>(sp => new SearchSimilarPosts(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IRelatedConcepts, RelatedConceptsReader>();
        services.AddTransient<IKindReader>(sp => new DynamicFieldsKinds(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IDisplayCatalog>(sp => new DynamicFieldsDisplays(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IDisplayChecker>(sp => new DynamicFieldsDisplayChecker(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IPostFeatureReader>(sp => new ContentPostFeatures(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IDeskReader>(sp => new ShiftsDeskReader(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<ITeamDirectory>(sp => new OrganizationTeamDirectory(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>(), sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddTransient<IMediaReader>(sp => new MediaFilesReader(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IComposeValues>(sp => new ContentComposeValues(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>(), sp.GetRequiredService<IFieldCatalog>()));
        services.AddTransient<IDesignReader>(sp => new ContentDesignerDesigns(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        services.AddTransient<IGroundingSource>(sp => new SearchGrounding(sp.GetRequiredService<ModuleHttp>().Create(calls),
            sp.GetRequiredService<IOptions<AiOptions>>()));
        return services;
    }
}
