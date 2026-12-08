using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts.Lookups;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;

namespace soft.square.net.WebApi.Modules.Ai.Web.Lookups;

/// <summary>
/// The module's lookups (<c>GET /api/ai/lookups/{name}</c>), over the current tenant's rows. Both need
/// <see cref="AiPermissions.Configure"/>, the permission that already reads the provider and adapter lists.
/// <list type="bullet">
/// <item><c>ai.providers</c>: the tenant's configured providers. Key = the provider id, text = its name, columns = kind,
/// region, chat model and whether it is enabled. Never the API key (not even its hint) or the endpoint: the row type has
/// no such fields.</item>
/// <item><c>ai.adapters</c>: the tenant's LoRA adapters (A6), newest first. Key = the adapter id, text = the model name
/// that serves it, columns = capability, base model, status, rollout and kind. Adapters are served by the local model
/// runner, not by a configured provider, so this lookup does not cascade from <c>ai.providers</c>.</item>
/// </list>
/// The rows carry no Arabic text: provider names and model names are the tenant's own identifiers, in one language.
/// </summary>
public sealed class AiLookups : ILookupModule
{
    public const string Providers = "providers";
    public const string Adapters = "adapters";

    public void Register(ILookupBuilder lookups)
    {
        lookups.For<ProviderLookupRow>(Providers)
            .Label("AI providers", "The tenant's configured model providers (no keys, no endpoints).")
            .Permission(AiPermissions.Configure)
            .Source(ProviderLookupRow.Query)
            .Key(r => r.Id)
            .Text(r => r.Name)
            .SearchOn(nameof(ProviderLookupRow.Name), nameof(ProviderLookupRow.ChatModel))
            .OrderBy(r => r.Name)
            .FilterOn(nameof(ProviderLookupRow.Kind), "Kind")
            .FilterOn(nameof(ProviderLookupRow.Enabled), "Enabled")
            .Columns(nameof(ProviderLookupRow.Kind), nameof(ProviderLookupRow.Region), nameof(ProviderLookupRow.ChatModel),
                nameof(ProviderLookupRow.Enabled));

        lookups.For<AdapterLookupRow>(Adapters)
            .Label("AI adapters", "The tenant's trained adapters, by the model name that serves them.")
            .Permission(AiPermissions.Configure)
            .Source(AdapterLookupRow.Query)
            .Key(r => r.Id)
            .Text(r => r.ServingModel)
            .SearchOn(nameof(AdapterLookupRow.ServingModel), nameof(AdapterLookupRow.BaseModel), nameof(AdapterLookupRow.Capability))
            .OrderBy(r => r.Id, descending: true)
            .FilterOn(nameof(AdapterLookupRow.Capability), "Capability")
            .FilterOn(nameof(AdapterLookupRow.Status), "Status")
            .FilterOn(nameof(AdapterLookupRow.Kind), "Kind")
            .Columns(nameof(AdapterLookupRow.Capability), nameof(AdapterLookupRow.BaseModel), nameof(AdapterLookupRow.Status),
                nameof(AdapterLookupRow.RolloutPercent), nameof(AdapterLookupRow.Kind));
    }
}

/// <summary>One row of <c>ai.providers</c>. Deliberately without the endpoint and the API key (encrypted or hinted).</summary>
public sealed class ProviderLookupRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Region { get; set; }
    public string ChatModel { get; set; } = "";
    public bool Enabled { get; set; }

    public static IQueryable<ProviderLookupRow> Query(IServiceProvider services) =>
        services.GetRequiredService<AiDbContext>().Providers.AsNoTracking().Select(p => new ProviderLookupRow
        {
            Id = p.Id, Name = p.Name, Kind = p.Kind, Region = p.Region, ChatModel = p.ChatModel, Enabled = p.Enabled
        });
}

/// <summary>One row of <c>ai.adapters</c>. Without a shared adapter's sources (the contributors' dataset hashes).</summary>
public sealed class AdapterLookupRow
{
    public int Id { get; set; }
    public string ServingModel { get; set; } = "";
    public string Capability { get; set; } = "";
    public string BaseModel { get; set; } = "";
    public AdapterStatus Status { get; set; }
    public int RolloutPercent { get; set; }
    public AdapterKind Kind { get; set; }

    public static IQueryable<AdapterLookupRow> Query(IServiceProvider services) =>
        services.GetRequiredService<AiDbContext>().Adapters.AsNoTracking().Select(a => new AdapterLookupRow
        {
            Id = a.Id, ServingModel = a.ServingModel, Capability = a.Capability, BaseModel = a.BaseModel, Status = a.Status,
            RolloutPercent = a.RolloutPercent, Kind = a.Kind
        });
}
