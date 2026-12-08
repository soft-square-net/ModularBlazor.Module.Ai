using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Ai.IntegrationTests.Data;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.Web.Lookups;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Lookups;

/// <summary><c>ai.providers</c> and <c>ai.adapters</c>: their declaration and their sources on a real database.</summary>
public sealed class AiLookupsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
    private readonly AiDatabase _database = new();
    private readonly RecordingLookupBuilder _lookups = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public AiLookupsTests() => new AiLookups().Register(_lookups);

    public void Dispose() => _database.Dispose();

    private RecordingLookupBuilder.Recorded<ProviderLookupRow> Providers => _lookups.Get<ProviderLookupRow>(AiLookups.Providers);
    private RecordingLookupBuilder.Recorded<AdapterLookupRow> Adapters => _lookups.Get<AdapterLookupRow>(AiLookups.Adapters);

    [Fact]
    public void Declares_both_behind_the_configure_permission()
    {
        _lookups.Lookups.Keys.ShouldBe([AiLookups.Providers, AiLookups.Adapters], ignoreOrder: true);
        Providers.PermissionName.ShouldBe(AiPermissions.Configure);
        Adapters.PermissionName.ShouldBe(AiPermissions.Configure);
        AiPermissions.All.Select(p => p.Name).ShouldContain(AiPermissions.Configure);

        Providers.KeyExpression!.Body.ToString().ShouldBe("r.Id");
        Providers.TextExpression!.Body.ToString().ShouldBe("r.Name");
        Providers.ColumnFields.ShouldBe(["Kind", "Region", "ChatModel", "Enabled"]);
        Providers.FilterFields.ShouldBe(["Kind", "Enabled"]);

        Adapters.KeyExpression!.Body.ToString().ShouldBe("r.Id");
        Adapters.TextExpression!.Body.ToString().ShouldBe("r.ServingModel");
        Adapters.ColumnFields.ShouldBe(["Capability", "BaseModel", "Status", "RolloutPercent", "Kind"]);
        Adapters.FilterFields.ShouldBe(["Capability", "Status", "Kind"]);
    }

    [Fact]
    public void The_provider_row_has_no_key_and_no_endpoint()
    {
        var fields = typeof(ProviderLookupRow).GetProperties().Select(p => p.Name).ToList();
        fields.ShouldNotContain(nameof(AiProvider.Endpoint));
        fields.ShouldNotContain(nameof(AiProvider.ProtectedSecret));
        fields.ShouldNotContain(nameof(AiProvider.SecretHint));
        fields.ShouldNotContain(nameof(AiProvider.ApiVersion));
        typeof(AdapterLookupRow).GetProperties().Select(p => p.Name).ShouldNotContain(nameof(AdapterVersion.Sources));
    }

    [Fact]
    public async Task Providers_list_the_tenants_own_by_name_and_resolve_by_id()
    {
        int ollama;
        await using (var context = _database.For("acme"))
        {
            var repository = new EfRepository<AiProvider>(context);
            var local = await repository.AddAsync(AiProvider.Create("u1", "Local Ollama", ProviderKinds.Ollama, "http://localhost:11434", null, "qwen3:8b", null, true, Now), Ct);
            var external = AiProvider.Create("u1", "Azure EU", ProviderKinds.AzureOpenAi, "https://example.invalid", "eu", "gpt-4.1-mini", null, false, Now);
            external.SetSecret("protected", "sk-test-0000000000", Now);
            await repository.AddAsync(external, Ct);
            ollama = local.Id;
        }
        await using (var other = _database.For("globex"))
            await new EfRepository<AiProvider>(other).AddAsync(AiProvider.Create("u2", "Other tenant", ProviderKinds.OpenAi, null, null, "gpt-4.1", null, true, Now), Ct);

        await using var acme = _database.For("acme");
        var services = new Services(acme);
        var rows = Providers.Search(services);
        rows.Select(r => r.Name).ShouldBe(["Azure EU", "Local Ollama"]);
        var azure = rows[0];
        (azure.Kind, azure.Region, azure.ChatModel, azure.Enabled).ShouldBe((ProviderKinds.AzureOpenAi, "eu", "gpt-4.1-mini", false));

        Providers.Search(services, "qwen").Select(r => r.Name).ShouldBe(["Local Ollama"]);
        Providers.Resolve(services, ollama.ToString(), "999").Select(r => r.Name).ShouldBe(["Local Ollama"]);
    }

    [Fact]
    public async Task Adapters_list_the_tenants_own_newest_first()
    {
        await using (var context = _database.For("acme"))
        {
            var dataset = TrainingDataset.Create("seo", 1, TrainingConsent.OwnAdapter, 10, "{}", new string('a', 64), "", "u1", Now);
            var repository = new EfRepository<AdapterVersion>(context);
            await repository.AddAsync(AdapterVersion.Register("seo", "qwen3:4b", "qwen3-4b-seo-acme-v1", dataset, "trainer", Now), Ct);
            var v2 = AdapterVersion.Register("seo", "qwen3:4b", "qwen3-4b-seo-acme-v2", dataset, "trainer", Now);
            v2.Promote(null, "qwen3:4b", 10, Now);
            await repository.AddAsync(v2, Ct);
        }
        await using (var other = _database.For("globex"))
        {
            var dataset = TrainingDataset.Create("seo", 1, TrainingConsent.OwnAdapter, 10, "{}", new string('b', 64), "", "u2", Now);
            await new EfRepository<AdapterVersion>(other).AddAsync(AdapterVersion.Register("seo", "qwen3:4b", "qwen3-4b-seo-globex-v1", dataset, "trainer", Now), Ct);
        }

        await using var acme = _database.For("acme");
        var services = new Services(acme);
        var rows = Adapters.Search(services);
        rows.Select(r => r.ServingModel).ShouldBe(["qwen3-4b-seo-acme-v2", "qwen3-4b-seo-acme-v1"]);
        (rows[0].Status, rows[0].RolloutPercent, rows[0].Capability, rows[0].Kind).ShouldBe((AdapterStatus.Active, 10, "seo", AdapterKind.Own));

        Adapters.Search(services, "v1").Select(r => r.ServingModel).ShouldBe(["qwen3-4b-seo-acme-v1"]);
        Adapters.Resolve(services, rows[1].Id.ToString()).Single().Status.ShouldBe(AdapterStatus.Candidate);
    }

    private sealed class Services(AiDbContext context) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(AiDbContext) ? context : null;
    }
}
