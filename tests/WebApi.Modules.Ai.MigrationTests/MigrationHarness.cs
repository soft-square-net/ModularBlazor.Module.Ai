using Ardalis.Result;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Security;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;

namespace soft.square.net.WebApi.Modules.Ai.MigrationTests;

/// <summary>
/// One engine's migration set against a real database of that engine in Docker:
/// <list type="number">
/// <item>its model snapshot matches the model (no pending model changes; no database needed);</item>
/// <item>every migration applies to an empty database, in order;</item>
/// <item>the A6 training flow runs on it through the module's handlers: kept feedback (Arabic, captured with and without consent)
/// exports to a dataset longer than Oracle's 2000-character NVARCHAR2 limit that reads back whole and hash-equal; a second
/// dataset row with the same version is refused by the unique index; an adapter registers, is reported on, passes the gate
/// and is promoted; a failing candidate is not; a passing one replaces it; the rollout widens and stays sticky; rollback
/// brings the previous model name back; another tenant sees none of it;</item>
/// <item>every migration's Down runs (down to an empty schema), and every Up again.</item>
/// </list>
/// Without Docker the database tests are skipped. All records are made up here.
/// </summary>
public abstract class MigrationHarness
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    /// <summary>The A6 migration (its id ends with this name on every engine).</summary>
    private const string TrainingMigration = "_TrainingAndAdapters";

    private readonly AiOptions _options = new() { Ollama = { Endpoint = "http://ollama:11434", ChatModel = "qwen3:4b" }, Training = { MinPairs = 3 } };

    protected abstract DatabaseProvider Provider { get; }

    /// <summary>The engine's container (not started).</summary>
    protected abstract IDatabaseContainer CreateContainer();

    /// <summary>A connection string that is never opened (the model check needs none).</summary>
    protected abstract string OfflineConnection { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IOptions<AiOptions> Opts => Options.Create(_options);

    [Fact]
    public void TheModelSnapshotMatchesTheModel()
    {
        using var context = Context(OfflineConnection);

        context.Database.HasPendingModelChanges().ShouldBeFalse($"{Provider}: the model has changes no migration has: add one.");
    }

    [Fact]
    public async Task AppliesEveryMigrationRunsTheTrainingFlowAndGoesDownAndUpAgain()
    {
        await using var container = await StartAsync();
        var connection = container.GetConnectionString();

        // 1. Every migration, from an empty database.
        await using (var context = Context(connection))
        {
            var all = context.Database.GetMigrations().ToList();
            all.ShouldContain(m => m.EndsWith(TrainingMigration, StringComparison.Ordinal));
            await context.Database.MigrateAsync(Ct);
            (await context.Database.GetAppliedMigrationsAsync(Ct)).ShouldBe(all);
        }

        // 2. The training flow.
        await TrainingFlowAsync(connection);

        // 3. Every Down, then every Up again; the training tables come back empty.
        await using (var context = Context(connection))
        {
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync(Before(context, TrainingMigration), Ct);
            (await context.Database.GetAppliedMigrationsAsync(Ct)).ShouldNotContain(m => m.EndsWith(TrainingMigration, StringComparison.Ordinal));
            await migrator.MigrateAsync(Migration.InitialDatabase, Ct);
            (await context.Database.GetAppliedMigrationsAsync(Ct)).ShouldBeEmpty();
            await context.Database.MigrateAsync(Ct);
            (await context.Database.GetPendingMigrationsAsync(Ct)).ShouldBeEmpty();
            (await context.TrainingDatasets.CountAsync(Ct)).ShouldBe(0);
            (await context.Adapters.CountAsync(Ct)).ShouldBe(0);
            (await context.EvalRuns.CountAsync(Ct)).ShouldBe(0);
        }
    }

    private async Task TrainingFlowAsync(string connection)
    {
        await SeedAsync(connection, "acme");

        // Export: only the records whose consent allowed it, the text whole (Arabic, longer than 2000 characters).
        var first = await ExportAsync(connection);
        first.IsSuccess.ShouldBeTrue(string.Join(",", first.Errors));
        first.Value.RecordCount.ShouldBe(12);
        await using (var context = Context(connection))
        {
            var stored = await new EfRepository<TrainingDataset>(context).FirstOrDefaultAsync(new DatasetByIdSpec(first.Value.Id), Ct);
            stored.ShouldNotBeNull();
            stored.Content.Length.ShouldBeGreaterThan(4000);
            // The pairs are JSON lines (Arabic escaped as \uXXXX): read them back as text.
            var inputs = stored.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => System.Text.Json.JsonDocument.Parse(line).RootElement.GetProperty("input").GetString()!).ToList();
            inputs.Count.ShouldBe(12);
            inputs.ShouldAllBe(input => input.Contains("غمرت الأمطار"));
            inputs.ShouldNotContain(input => input.Contains("بلا موافقة"));
            Sha256(stored.Content).ShouldBe(stored.ContentHash);
            stored.Manifest.ShouldContain(DatasetExporter.Format);
        }

        // The version is unique per tenant and capability: a second row with it is refused by the database.
        await using (var context = Context(connection))
        {
            context.TrainingDatasets.Add(TrainingDataset.Create("seo", first.Value.Version, TrainingConsent.OwnAdapter, 1, "{}", "x", "x", "admin", Now));
            await Should.ThrowAsync<DbUpdateException>(() => context.SaveChangesAsync(Ct));
        }

        // A passing candidate is promoted at the first rollout step.
        var v1 = await RegisterAsync(connection, first.Value.Id, "qwen3-4b-seo-acme-v1");
        await ReportAsync(connection, v1.Id, EvalRoles.Baseline, "qwen3:4b", 0.57);
        await ReportAsync(connection, v1.Id, EvalRoles.Candidate, v1.ServingModel, 0.65);
        var promoted = await PromoteAsync(connection, v1.Id);
        promoted.IsSuccess.ShouldBeTrue(string.Join(",", promoted.Errors));
        promoted.Value.RolloutPercent.ShouldBe(10);

        // The rollout widens; each user keeps one answer.
        await using (var context = Context(connection))
        {
            var widened = await new SetRolloutHandler(new EfRepository<AdapterVersion>(context)).Handle(new SetRolloutCommand(v1.Id, 50), Ct);
            widened.IsSuccess.ShouldBeTrue(string.Join(",", widened.Errors));
        }
        var users = Enumerable.Range(0, 40).Select(i => $"user-{i}").ToList();
        var served = new List<string?>();
        foreach (var user in users) served.Add(await ModelForAsync(connection, "acme", user));
        served.ShouldContain(v1.ServingModel);
        promoted.Value.PreviousModel.ShouldNotBeNull();
        served.ShouldContain(promoted.Value.PreviousModel); // outside the rollout: the model it replaced
        foreach (var (user, model) in users.Zip(served)) (await ModelForAsync(connection, "acme", user)).ShouldBe(model);

        // A second dataset and a failing candidate: not promoted.
        await SeedAsync(connection, "acme", "more");
        var second = await ExportAsync(connection);
        second.IsSuccess.ShouldBeTrue(string.Join(",", second.Errors));
        second.Value.Version.ShouldBe(first.Value.Version + 1);
        var failing = await RegisterAsync(connection, second.Value.Id, "qwen3-4b-seo-acme-v2");
        await ReportAsync(connection, failing.Id, EvalRoles.Baseline, v1.ServingModel, 0.65); // the baseline is what serves now
        await ReportAsync(connection, failing.Id, EvalRoles.Candidate, failing.ServingModel, 0.66); // +0.01: under the +0.03 the gate needs
        var refused = await PromoteAsync(connection, failing.Id);
        refused.Status.ShouldBe(ResultStatus.Conflict);
        string.Join(",", refused.Errors).ShouldContain("F1");

        // A passing one replaces v1; rollback is one action and v1's name serves again.
        var v3 = await RegisterAsync(connection, second.Value.Id, "qwen3-4b-seo-acme-v2b");
        await ReportAsync(connection, v3.Id, EvalRoles.Baseline, v1.ServingModel, 0.65);
        await ReportAsync(connection, v3.Id, EvalRoles.Candidate, v3.ServingModel, 0.70);
        var replaced = await PromoteAsync(connection, v3.Id);
        replaced.IsSuccess.ShouldBeTrue(string.Join(",", replaced.Errors));
        replaced.Value.PreviousModel.ShouldBe(v1.ServingModel);
        await using (var context = Context(connection))
        {
            var back = await new RollbackHandler(new EfRepository<AdapterVersion>(context), Opts, TimeProvider.System).Handle(new RollbackCommand("seo"), Ct);
            back.IsSuccess.ShouldBeTrue(string.Join(",", back.Errors));
            back.Value.ServingModel.ShouldBe(v1.ServingModel);
            var active = await new EfRepository<AdapterVersion>(context).ListAsync(new ActiveAdapterSpec("seo"), Ct);
            active.ShouldHaveSingleItem().ServingModel.ShouldBe(v1.ServingModel);
            active[0].RolloutPercent.ShouldBe(100);
        }
        foreach (var user in users.Take(5)) (await ModelForAsync(connection, "acme", user)).ShouldBe(v1.ServingModel);

        // Another tenant sees none of it.
        await using (var other = Context(connection, "globex"))
        {
            (await other.TrainingDatasets.CountAsync(Ct)).ShouldBe(0);
            (await other.Adapters.CountAsync(Ct)).ShouldBe(0);
            (await other.EvalRuns.CountAsync(Ct)).ShouldBe(0);
        }
        (await ModelForAsync(connection, "globex", users[0])).ShouldBeNull();

        // A shared adapter (another tenant): 40 source hashes pass Oracle's 2000-character limit; kind and deadline round-trip.
        var hashes = Enumerable.Range(0, 40).Select(i => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(BitConverter.GetBytes(i)))).ToList();
        int sharedId;
        await using (var context = Context(connection, "initech"))
        {
            var dataset = TrainingDataset.Create("seo", 1, TrainingConsent.Contribute, 1, "{}", hashes[7], "{}\n", "admin", Now);
            await new EfRepository<TrainingDataset>(context).AddAsync(dataset, Ct);
            var shared = AdapterVersion.RegisterShared("seo", "qwen3:4b", "qwen3-4b-seo-shared-0a1b2c3d", dataset, hashes, "trainer", Now);
            await new EfRepository<AdapterVersion>(context).AddAsync(shared, Ct);
            sharedId = shared.Id;
        }
        await using (var context = Context(connection, "initech"))
        {
            var withdrawn = await new WithdrawSourceHandler(new EfRepository<AdapterVersion>(context), Opts, TimeProvider.System)
                .Handle(new WithdrawSourceCommand(new WithdrawSourceRequest(hashes[3])), Ct);
            withdrawn.Value.Adapters.ShouldHaveSingleItem().Id.ShouldBe(sharedId);
        }
        await using (var context = Context(connection, "initech"))
        {
            var stored = (await new EfRepository<AdapterVersion>(context).ListAsync(new SharedAdaptersSpec(), Ct)).ShouldHaveSingleItem();
            stored.Kind.ShouldBe(AdapterKind.Shared);
            stored.SourceHashes.ShouldBe(hashes.Order(StringComparer.Ordinal).ToList());
            stored.RetireBy.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddDays(13));
            (await context.Adapters.CountAsync(a => a.Kind == AdapterKind.Own, Ct)).ShouldBe(0);
        }
        await using (var acmeContext = Context(connection))
            (await acmeContext.Adapters.CountAsync(a => a.Kind == AdapterKind.Shared, Ct)).ShouldBe(0);
    }

    /// <summary>The tenant's settings (once, own-adapter consent) and 12 kept suggestions with consent plus 2 without, all made up.</summary>
    private async Task SeedAsync(string connection, string tenant, string prefix = "story")
    {
        await using var context = Context(connection, tenant);
        var settings = new EfRepository<AiSettings>(context);
        if (await settings.FirstOrDefaultAsync(new Core.SettingsAggregate.Specifications.TenantSettingsSpec(), Ct) is null)
        {
            var created = AiSettings.Default();
            created.Update("admin", true, null, [], Now.AddDays(-30), true, TrainingConsent.OwnAdapter);
            await settings.AddAsync(created, Ct);
        }

        var feedback = new EfRepository<AiFeedback>(context);
        // About 330 characters each: twelve of them pass Oracle's 2000-character NVARCHAR2 limit several times over.
        var text = string.Concat(Enumerable.Repeat("غمرت الأمطار الغزيرة الساحل وأغلقت الطرق الرئيسية. ", 6));
        for (var i = 0; i < 14; i++)
        {
            var consented = i < 12;
            var input = $"{prefix} {i} — {(consented ? text : "بلا موافقة " + text)}";
            var answer = $"{{\"description\":\"أمطار غزيرة تغمر الساحل {prefix} {i}.\"}}";
            await feedback.AddAsync(AiFeedback.Capture($"job-{prefix}-{i}", "p1", "u1", "seo", "values", "post.news", "ar", FeedbackShape.Hash(input),
                input[..Math.Min(input.Length, AiFeedback.InputMaxLength)], answer, answer, FeedbackDispositions.Accepted, "ollama:qwen3:4b", false,
                consented ? TrainingConsent.OwnAdapter : TrainingConsent.None, Now.AddHours(-i - 1), 365, postId: 1000 + i), Ct);
        }
    }

    private async Task<Result<DatasetSummary>> ExportAsync(string connection)
    {
        await using var context = Context(connection);
        return await new CreateDatasetHandler(new EfRepository<AiSettings>(context), new EfRepository<AiFeedback>(context), new EfRepository<TrainingDataset>(context),
            new EfRepository<AdapterVersion>(context), Who("admin"), Opts, TimeProvider.System).Handle(new CreateDatasetCommand(new CreateDatasetRequest("seo")), Ct);
    }

    private async Task<AdapterDto> RegisterAsync(string connection, int datasetId, string serving)
    {
        await using var context = Context(connection);
        var result = await new RegisterAdapterHandler(new EfRepository<TrainingDataset>(context), new EfRepository<AdapterVersion>(context),
            new EfRepository<AdapterVersion>(context), new EfRepository<AiSettings>(context), Who("trainer"), Opts, TimeProvider.System)
            .Handle(new RegisterAdapterCommand(new RegisterAdapterRequest("seo", datasetId, "qwen3:4b", serving)), Ct);
        result.IsSuccess.ShouldBeTrue(string.Join(",", result.Errors));
        return result.Value;
    }

    private async Task ReportAsync(string connection, int adapterId, string role, string model, double keywordF1)
    {
        await using var context = Context(connection);
        var scores = new Dictionary<string, CultureScores> { ["ar"] = new(32, 1, 0.98, keywordF1, 2.6), ["en"] = new(32, 1, 0.98, keywordF1, 2.6) };
        var result = await new ReportEvalHandler(new EfRepository<AdapterVersion>(context), new EfRepository<EvalRun>(context), Who("trainer"), TimeProvider.System)
            .Handle(new ReportEvalCommand(adapterId, new EvalReportRequest(role, model, "seo-v1", "set-1", scores)), Ct);
        result.IsSuccess.ShouldBeTrue(string.Join(",", result.Errors));
    }

    private async Task<Result<AdapterDto>> PromoteAsync(string connection, int adapterId)
    {
        await using var context = Context(connection);
        return await new PromoteAdapterHandler(new EfRepository<AdapterVersion>(context), new EfRepository<AdapterVersion>(context), new EfRepository<EvalRun>(context),
            new EfRepository<TrainingDataset>(context), new EfRepository<AiSettings>(context), Opts, TimeProvider.System).Handle(new PromoteAdapterCommand(adapterId), Ct);
    }

    /// <summary>The model name the router would use for one user (null: the route's own model).</summary>
    private async Task<string?> ModelForAsync(string connection, string tenant, string user)
    {
        await using var context = Context(connection, tenant);
        return await new AdapterModelSelector(new EfRepository<AdapterVersion>(context), new EfRepository<AiSettings>(context), new TestTenant(tenant), Opts, TimeProvider.System)
            .ModelForAsync("seo", user, Ct);
    }

    private static IAccessScopes Who(string user)
    {
        var access = Substitute.For<IAccessScopes>();
        access.UserId.Returns(user);
        return access;
    }

    private static string Sha256(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    /// <summary>The migration just before the one whose id ends with <paramref name="name"/>.</summary>
    private static string Before(AiDbContext context, string name)
    {
        var all = context.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith(name, StringComparison.Ordinal));
        index.ShouldBeGreaterThan(0, $"the migration {name} exists");
        return all[index - 1];
    }

    private async Task<IDatabaseContainer> StartAsync()
    {
        IDatabaseContainer container;
        try
        {
            container = CreateContainer();
            await container.StartAsync(Ct);
        }
        catch (Exception e) when (e is DockerUnavailableException || e.InnerException is DockerUnavailableException)
        {
            Assert.Skip($"{Provider}: Docker is not available ({e.Message}).");
            throw; // not reached
        }
        return container;
    }

    /// <summary>A context on <paramref name="connection"/> with this engine's migration set, as the platform builds it.</summary>
    private AiDbContext Context(string connection, string tenant = "acme")
    {
        var services = new ServiceCollection();
        services.AddScoped<DomainEventDispatcher>();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        var provider = services.BuildServiceProvider().CreateScope().ServiceProvider;

        var options = new DbContextOptionsBuilder<AiDbContext>();
        DatabaseProviderAdapter.For(Provider).Use(options, connection, "ai_tests");
        options.ReplaceService<IMigrationsAssembly, ProviderMigrationsAssembly>();
        options.UseApplicationServiceProvider(provider);
        return new AiDbContext(options.Options, new TestTenant(tenant));
    }

    private sealed class TestTenant(string id) : ITenantContext
    {
        public TenantInfo? Tenant { get; } = new(id, id, TenantStatus.Active, [], "", "ai_tests");
        public string? ResolvedBy => "test";
    }
}
