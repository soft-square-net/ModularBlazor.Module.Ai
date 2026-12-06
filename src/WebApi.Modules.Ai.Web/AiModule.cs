using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts;
using soft.square.net.WebApi.Contracts.Providers;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.Web.Configurations;

namespace soft.square.net.WebApi.Modules.Ai.Web;

/// <summary>
/// The module: its manifest (id, name, version, route prefix, default settings, permissions) and its services.
/// This is the composition root (the Ardalis template's Program.cs): the runtime creates it, reads the manifest and
/// calls <see cref="ConfigureServices"/> on the module's own container; the endpoints are in
/// <see cref="AiRoutes"/>, mapped under <c>/api/ai</c>. Tenant data, schema "ai".
/// <para>The module sends live messages on the user's own topic only (<c>user:{id}</c>, declared by the platform), so it
/// declares no live topic kinds; it neither publishes nor subscribes to integration events.</para>
/// <para>It provides one keyword suggester (<c>keyword-suggester</c> / <c>ai</c>, <see cref="AiKeywordSuggester"/>):
/// Module.Seo's "Suggest with AI".</para>
/// </summary>
public sealed class AiModule : IRuntimeModule
{
    public ModuleManifest Manifest { get; } = new("ai", "AI assistant", "0.1.0", "ai")
    {
        Description = "The newsroom's AI assistant: suggestions (SEO first) from local models, with per-tenant providers, keys, policies and usage.",
        // ApiBaseUrl is the gateway, for Content (posts) and DynamicFields (schemas, validation).
        // Ollama is the operator's local model server: every tenant's default local provider.
        DefaultSettings = new Dictionary<string, string?>
        {
            ["Ai:MaxPageSize"] = "100",
            ["Ai:ApiBaseUrl"] = "",
            ["Ai:Ollama:Endpoint"] = "",
            ["Ai:Ollama:ChatModel"] = "qwen3:8b",
            ["Ai:Ollama:StructuredModel"] = "",
            ["Ai:Ollama:Parallel"] = "2",
            ["Ai:JobRetentionMinutes"] = "10",
            ["Ai:ChunkIntervalMs"] = "120",
            ["Ai:MaxQueuedJobs"] = "50",
            ["Ai:MaxContextChars"] = "6000",
            ["Ai:CallTimeoutSeconds"] = "180",
            ["Ai:GroundingPassages"] = "3",
            ["Ai:GroundingPassageChars"] = "400"
        },
        Permissions = AiPermissions.All,
        // "Suggest with AI" in Module.Seo's keyword suggestions: on request only; it checks ai.use itself.
        Providers = [new ModuleProvider(ProviderContracts.KeywordSuggester, AiKeywordSuggester.ProviderKey)]
    };

    public void ConfigureServices(IServiceCollection services, IConfiguration settings) => services.AddServiceConfigs(settings);
}
