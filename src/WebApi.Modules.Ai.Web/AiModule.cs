using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts;
using soft.square.net.WebApi.Modules.Ai.Web.Configurations;

namespace soft.square.net.WebApi.Modules.Ai.Web;

/// <summary>
/// The module: its manifest (id, name, version, route prefix, default settings, permissions) and its services.
/// This is the composition root (the Ardalis template's Program.cs): the runtime creates it, reads the manifest and
/// calls <see cref="ConfigureServices"/> on the module's own container; the endpoints are in
/// <see cref="AiRoutes"/>, mapped under <c>/api/ai</c>. Tenant data, schema "ai".
/// </summary>
public sealed class AiModule : IRuntimeModule
{
    public ModuleManifest Manifest { get; } = new("ai", "Ai", "0.1.0", "ai")
    {
        Description = "Ai: notes per tenant (the template's example; replace with the module's own features).",
        DefaultSettings = new Dictionary<string, string?> { ["Ai:MaxPageSize"] = "100" },
        Permissions = AiPermissions.All,
        // Integration event patterns this module handles: the host binds the module's queue to them at install.
        Subscriptions = AiEvents.Subscriptions,
        // Live topic kinds (ai:note:{id}) and the permission a browser needs to subscribe to one.
        LiveTopics = AiEvents.LiveTopicKinds
    };

    public void ConfigureServices(IServiceCollection services, IConfiguration settings) => services.AddServiceConfigs(settings);
}
