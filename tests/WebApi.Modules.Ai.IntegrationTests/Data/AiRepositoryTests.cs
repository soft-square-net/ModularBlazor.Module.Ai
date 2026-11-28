using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Data;

public sealed class AiRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private readonly AiDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task A_provider_round_trips_with_its_encrypted_key_and_stays_in_its_tenant()
    {
        int id;
        await using (var context = _db.For("acme"))
        {
            var provider = AiProvider.Create("u1", "OpenAI", ProviderKinds.OpenAi, null, "EU", "gpt-4.1-mini", "gpt-4.1", true, Now);
            provider.SetSecret("cipher-text", "sk-abcdefghijWXYZ", Now);
            await new EfRepository<AiProvider>(context).AddAsync(provider);
            id = provider.Id;
        }

        await using (var context = _db.For("acme"))
        {
            var loaded = await new EfRepository<AiProvider>(context).FirstOrDefaultAsync(new ProviderByIdSpec(id));
            loaded.ShouldNotBeNull();
            loaded.TenantId.ShouldBe("acme");
            loaded.Region.ShouldBe("eu");
            loaded.ProtectedSecret.ShouldBe("cipher-text");
            loaded.SecretHint.ShouldBe("WXYZ");
        }

        await using (var context = _db.For("other"))
            (await new EfRepository<AiProvider>(context).ListAsync(new ProvidersSpec())).ShouldBeEmpty();
    }

    [Fact]
    public async Task Settings_keep_their_policies_and_replace_them_on_update()
    {
        await using (var context = _db.For("acme"))
        {
            var settings = AiSettings.Default();
            settings.Update("u1", false, 50_000, [new PolicyChange(Capabilities.Seo, RoutingMode.External, null, 7),
                new PolicyChange(Capabilities.Compose, RoutingMode.Off, null, null)], Now);
            await new EfRepository<AiSettings>(context).AddAsync(settings);
        }

        await using (var context = _db.For("acme"))
        {
            var repository = new EfRepository<AiSettings>(context);
            var settings = (await repository.FirstOrDefaultAsync(new TenantSettingsSpec()))!;
            settings.Policies.Count.ShouldBe(2);
            settings.PolicyFor(Capabilities.Seo).ExternalProviderId.ShouldBe(7);

            settings.Update("u2", true, null, [new PolicyChange(Capabilities.Seo, RoutingMode.Local, null, null)], Now);
            await repository.UpdateAsync(settings);
        }

        await using (var context = _db.For("acme"))
        {
            var settings = (await new EfRepository<AiSettings>(context).FirstOrDefaultAsync(new TenantSettingsSpec()))!;
            settings.LocalOnly.ShouldBeTrue();
            settings.Policies.Count.ShouldBe(1);
            settings.PolicyFor(Capabilities.Seo).Mode.ShouldBe(RoutingMode.Local);
            (await context.Set<CapabilityPolicy>().CountAsync()).ShouldBe(1);
        }
    }

    [Fact]
    public async Task A_stale_settings_edit_fails_instead_of_overwriting()
    {
        await using (var context = _db.For("acme"))
            await new EfRepository<AiSettings>(context).AddAsync(AiSettings.Default());

        await using var first = _db.For("acme");
        await using var second = _db.For("acme");
        var a = (await new EfRepository<AiSettings>(first).FirstOrDefaultAsync(new TenantSettingsSpec()))!;
        var b = (await new EfRepository<AiSettings>(second).FirstOrDefaultAsync(new TenantSettingsSpec()))!;

        a.Update("u1", false, 10, [], Now);
        await new EfRepository<AiSettings>(first).UpdateAsync(a);
        b.Update("u2", true, 20, [], Now);

        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => new EfRepository<AiSettings>(second).UpdateAsync(b));
    }

    [Fact]
    public async Task Usage_in_a_month_counts_only_that_month_and_optionally_only_external_calls()
    {
        await using (var context = _db.For("acme"))
        {
            var repository = new EfRepository<AiUsageRecord>(context);
            await repository.AddRangeAsync([
                AiUsageRecord.Create("u1", Capabilities.Seo, ProviderKinds.Ollama, null, "qwen3:8b", false, 100, 50, TimeSpan.FromSeconds(2), UsageOutcomes.Ok, Now),
                AiUsageRecord.Create("u1", Capabilities.Seo, ProviderKinds.OpenAi, 7, "gpt-4.1", true, 300, 200, TimeSpan.FromSeconds(1), UsageOutcomes.Ok, Now),
                AiUsageRecord.Create("u1", Capabilities.Seo, ProviderKinds.OpenAi, 7, "gpt-4.1", true, 999, 999, TimeSpan.FromSeconds(1), UsageOutcomes.Ok, Now.AddMonths(-1))
            ]);
        }

        await using (var context = _db.For("acme"))
        {
            // SQLite cannot compare DateTimeOffset values in SQL (the four supported engines can), so the rows are read
            // back and the specification is applied to them in memory.
            var rows = await new EfRepository<AiUsageRecord>(context).ListAsync();
            rows.Count.ShouldBe(3);
            var month = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
            new UsageInMonthSpec(month, externalOnly: false).Evaluate(rows).Sum(u => u.TotalTokens).ShouldBe(650);
            new UsageInMonthSpec(month, externalOnly: true).Evaluate(rows).Sum(u => u.TotalTokens).ShouldBe(500);
        }
    }
}
