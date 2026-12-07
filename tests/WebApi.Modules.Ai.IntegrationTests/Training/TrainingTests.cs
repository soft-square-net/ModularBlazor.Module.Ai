using Ardalis.Result;
using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.WebApi.Contracts.Security;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.IntegrationTests.Data;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Settings;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;
using soft.square.net.WebApi.Data;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Training;

/// <summary>
/// A6 on real EF (SQLite): a dataset only holds records the consent snapshot allowed, a version never changes, a candidate adapter is
/// promoted only if the gate passes, the rollout is sticky, revoking consent switches the adapter off, and rollback is one action
/// that brings the previous model name back.
/// </summary>
public sealed class TrainingTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly AiDatabase _db = new();
    private readonly AiOptions _options = new() { Ollama = { Endpoint = "http://ollama:11434", ChatModel = "qwen3:4b" }, Training = { MinPairs = 3 } };
    private readonly Clock _clock = new(Start);

    public void Dispose() => _db.Dispose();

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Tenant(string id) : ITenantContext
    {
        public TenantInfo? TenantInfo { get; } = new(id, id, TenantStatus.Active, [], "", "");
        TenantInfo? ITenantContext.Tenant => TenantInfo;
        public string? ResolvedBy => "test";
    }

    private static IAccessScopes Who(string user = "admin")
    {
        var access = Substitute.For<IAccessScopes>();
        access.UserId.Returns(user);
        return access;
    }

    private IOptions<AiOptions> Opts => Options.Create(_options);

    private async Task SetConsent(string tenant, TrainingConsent consent, bool viaHandler = false)
    {
        await using var context = _db.For(tenant);
        var settings = new EfRepository<AiSettings>(context);
        var row = await settings.FirstOrDefaultAsync(new soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications.TenantSettingsSpec());
        if (viaHandler)
        {
            var handler = new UpdateSettingsHandler(settings, new EfRepository<AiProvider>(context), new EfRepository<AiUsageRecord>(context), Who(), Opts, _clock,
                new EfRepository<soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate.AiBehaviorEvent>(context), new EfRepository<TrainingDataset>(context));
            var result = await handler.Handle(new UpdateSettingsCommand(row!.Version, true, null, [], true, consent), default);
            result.IsSuccess.ShouldBeTrue();
            return;
        }

        var created = AiSettings.Default();
        created.Update("admin", true, null, [], Start, true, consent);
        await settings.AddAsync(created);
    }

    private async Task AddFeedback(string tenant, int count, TrainingConsent consent = TrainingConsent.OwnAdapter, string prefix = "story", string culture = "en")
    {
        await using var context = _db.For(tenant);
        var repository = new EfRepository<AiFeedback>(context);
        for (var i = 0; i < count; i++)
        {
            var input = $"{prefix} {i}";
            var draft = "{\"description\":\"Heavy rain flooded the coast.\"}";
            await repository.AddAsync(AiFeedback.Capture($"job{prefix}{i}", "p1", "u1", "seo", "values", "post.news", culture, FeedbackShape.Hash(input), input, draft, draft,
                "accepted", "ollama:qwen3:4b", false, consent, Start.AddHours(-i - 1), 365));
        }
    }

    private async Task<Result<DatasetSummary>> Export(string tenant, string? level = null)
    {
        await using var context = _db.For(tenant);
        return await new CreateDatasetHandler(new EfRepository<AiSettings>(context), new EfRepository<AiFeedback>(context), new EfRepository<TrainingDataset>(context),
            new EfRepository<AdapterVersion>(context), Who(), Opts, _clock).Handle(new CreateDatasetCommand(new CreateDatasetRequest("seo", level)), default);
    }

    private async Task<TrainingDataset> Stored(string tenant, int id)
    {
        await using var context = _db.For(tenant);
        return (await new EfRepository<TrainingDataset>(context).FirstOrDefaultAsync(new DatasetByIdSpec(id)))!;
    }

    private async Task<AdapterDto> Register(string tenant, int datasetId, string serving)
    {
        await using var context = _db.For(tenant);
        var result = await new RegisterAdapterHandler(new EfRepository<TrainingDataset>(context), new EfRepository<AdapterVersion>(context), new EfRepository<AdapterVersion>(context),
            new EfRepository<AiSettings>(context), Who("trainer"), Opts, _clock).Handle(new RegisterAdapterCommand(new RegisterAdapterRequest("seo", datasetId, "qwen3:4b", serving)), default);
        result.IsSuccess.ShouldBeTrue(string.Join(",", result.Errors));
        return result.Value;
    }

    private static Dictionary<string, CultureScores> Scores(double f1) =>
        new() { ["ar"] = new(32, 1, 0.98, f1, 2.6), ["en"] = new(32, 1, 0.98, f1, 2.6) };

    private async Task Report(string tenant, int adapterId, string role, string model, double f1, string hash = "set-1")
    {
        await using var context = _db.For(tenant);
        var result = await new ReportEvalHandler(new EfRepository<AdapterVersion>(context), new EfRepository<EvalRun>(context), Who("trainer"), _clock)
            .Handle(new ReportEvalCommand(adapterId, new EvalReportRequest(role, model, "seo-v1", hash, Scores(f1))), default);
        result.IsSuccess.ShouldBeTrue(string.Join(",", result.Errors));
    }

    private async Task<Result<AdapterDto>> Promote(string tenant, int adapterId)
    {
        await using var context = _db.For(tenant);
        return await new PromoteAdapterHandler(new EfRepository<AdapterVersion>(context), new EfRepository<AdapterVersion>(context), new EfRepository<EvalRun>(context),
            new EfRepository<TrainingDataset>(context), new EfRepository<AiSettings>(context), Opts, _clock).Handle(new PromoteAdapterCommand(adapterId), default);
    }

    private async Task<Result<RollbackResult>> Rollback(string tenant)
    {
        await using var context = _db.For(tenant);
        return await new RollbackHandler(new EfRepository<AdapterVersion>(context), Opts, _clock).Handle(new RollbackCommand("seo"), default);
    }

    private async Task<AdapterVersion> Adapter(string tenant, int id)
    {
        await using var context = _db.For(tenant);
        return (await new EfRepository<AdapterVersion>(context).FirstOrDefaultAsync(new AdapterByIdSpec(id)))!;
    }

    /// <summary>The model name the router gives one user (the same path a job takes).</summary>
    private async Task<string> ModelOf(string tenant, string user)
    {
        await using var context = _db.For(tenant);
        var clients = Substitute.For<IChatClientFactory>();
        clients.Supports(Arg.Any<string>()).Returns(true);
        var selector = new AdapterModelSelector(new EfRepository<AdapterVersion>(context), new EfRepository<AiSettings>(context), new Tenant(tenant), Opts, _clock);
        var router = new AiRouter(new EfRepository<AiSettings>(context), new EfRepository<AiProvider>(context), new EfRepository<AiUsageRecord>(context), clients, Opts, _clock, selector);
        return (await router.RouteAsync(Capabilities.Seo, default, user)).Value.Model;
    }

    /// <summary>A registered, evaluated candidate that passes the gate, ready to promote.</summary>
    private async Task<AdapterDto> PassingCandidate(string tenant, int datasetId, string serving, string baseline = "qwen3:4b")
    {
        var adapter = await Register(tenant, datasetId, serving);
        await Report(tenant, adapter.Id, EvalRoles.Baseline, baseline, 0.57);
        await Report(tenant, adapter.Id, EvalRoles.Candidate, serving, 0.65);
        return adapter;
    }

    // ---- consent and export ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_export_reads_the_posts_again_as_the_admin_and_includes_the_whole_text_only_while_it_is_unchanged()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        var empty = System.Text.Json.JsonSerializer.SerializeToElement(new { });
        PostForAi Post(int id, string text) => new(id, 1, $"Story {id}", "post.news", 1, empty, empty, [text]);
        var unchanged = Post(1, "Heavy rain flooded the coast on Monday.");
        var changed = Post(2, "Text the model saw.");
        await using (var context = _db.For("acme"))
        {
            var repository = new EfRepository<AiFeedback>(context);
            var draft = "{\"description\":\"Heavy rain floods the coast.\"}";
            foreach (var (post, at) in new[] { (unchanged, 1), (changed, 2), (Post(3, "Deleted since."), 3) })
                await repository.AddAsync(AiFeedback.Capture($"job{post.Id}", "p1", "u1", "seo", "values", "post.news", "en", FeedbackShape.InputHash(post),
                    $"Story {post.Id} — summary", draft, draft, "accepted", "ollama:qwen3:4b", false, TrainingConsent.OwnAdapter, Start.AddHours(-at), 365, post.Id));
        }

        var caller = new CallerCredentials("Bearer admin-token", "acme");
        var reader = Substitute.For<IPostReader>();
        reader.GetAsync(1, caller, Arg.Any<CancellationToken>()).Returns(unchanged);
        reader.GetAsync(2, caller, Arg.Any<CancellationToken>()).Returns(changed with { Texts = ["Edited after the suggestion."] });
        reader.GetAsync(3, caller, Arg.Any<CancellationToken>()).Returns((PostForAi?)null);
        _options.Training.MinPairs = 2;

        Result<DatasetSummary> result;
        await using (var context = _db.For("acme"))
            result = await new CreateDatasetHandler(new EfRepository<AiSettings>(context), new EfRepository<AiFeedback>(context), new EfRepository<TrainingDataset>(context),
                new EfRepository<AdapterVersion>(context), Who(), Opts, _clock, reader).Handle(new CreateDatasetCommand(new CreateDatasetRequest("seo"), caller), default);

        result.IsSuccess.ShouldBeTrue(string.Join(",", result.Errors));
        result.Value.RecordCount.ShouldBe(2); // the deleted post's pair is gone
        var stored = await Stored("acme", result.Value.Id);
        stored.Content.ShouldContain("Heavy rain flooded the coast on Monday.");
        stored.Content.ShouldNotContain("Edited after the suggestion.");
        var manifest = System.Text.Json.JsonDocument.Parse(stored.Manifest).RootElement;
        manifest.GetProperty("inputs").GetProperty("fullText").GetInt32().ShouldBe(1);
        manifest.GetProperty("inputs").GetProperty("changed").GetInt32().ShouldBe(1);
        manifest.GetProperty("excluded").GetProperty("postGone").GetInt32().ShouldBe(1);
        await reader.Received(3).GetAsync(Arg.Any<int>(), caller, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Nothing_is_exported_while_the_tenants_consent_is_none()
    {
        await SetConsent("acme", TrainingConsent.None);
        await AddFeedback("acme", 5);

        var result = await Export("acme");

        result.Status.ShouldBe(ResultStatus.Forbidden);
        await using var context = _db.For("acme");
        (await new EfRepository<TrainingDataset>(context).ListAsync(new DatasetsSpec())).ShouldBeEmpty();
    }

    [Fact]
    public async Task Records_captured_without_consent_are_not_in_the_export_even_after_the_tenant_consents_later()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 2, TrainingConsent.None, "before");
        await AddFeedback("acme", 3, TrainingConsent.OwnAdapter, "after");

        var result = await Export("acme");

        result.IsSuccess.ShouldBeTrue();
        result.Value.RecordCount.ShouldBe(3);
        var data = (await Stored("acme", result.Value.Id)).Content;
        data.ShouldContain("after 0");
        data.ShouldNotContain("before");
    }

    [Fact]
    public async Task Too_few_pairs_save_nothing_and_the_consent_level_is_checked_as_it_is_now()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 2);

        (await Export("acme")).Status.ShouldBe(ResultStatus.Conflict);
        await AddFeedback("acme", 3, TrainingConsent.Contribute, "shared");
        (await Export("acme", "contribute")).Status.ShouldBe(ResultStatus.Forbidden); // own-adapter now, not contribute
    }

    [Fact]
    public async Task A_dataset_version_is_immutable_a_new_export_is_a_new_version_and_the_old_bytes_stay()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3);
        var first = (await Export("acme")).Value;
        var before = await Stored("acme", first.Id);

        await AddFeedback("acme", 4, prefix: "later");
        var second = (await Export("acme")).Value;

        second.Version.ShouldBe(first.Version + 1);
        second.RecordCount.ShouldBe(7);
        var after = await Stored("acme", first.Id);
        after.Content.ShouldBe(before.Content);
        after.ContentHash.ShouldBe(before.ContentHash);
        after.Manifest.ShouldBe(before.Manifest);
        typeof(TrainingDataset).GetProperties().Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name).ShouldBe(["TenantId"]);
    }

    [Fact]
    public async Task One_tenants_dataset_never_holds_or_shows_another_tenants_records()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await SetConsent("other", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3, prefix: "acme-story");
        await AddFeedback("other", 3, prefix: "other-story");

        var made = (await Export("acme")).Value;

        (await Stored("acme", made.Id)).Content.ShouldNotContain("other-story");
        await using var context = _db.For("other");
        (await new EfRepository<TrainingDataset>(context).ListAsync(new DatasetsSpec())).ShouldBeEmpty();
    }

    [Fact]
    public async Task Old_dataset_versions_are_purged_except_those_an_adapter_uses()
    {
        _options.Training.KeepDatasetVersions = 2;
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3);
        var v1 = (await Export("acme")).Value;
        await Register("acme", v1.Id, "seo-v1");
        await Export("acme");
        await Export("acme");
        await Export("acme");

        await using var context = _db.For("acme");
        var versions = (await new EfRepository<TrainingDataset>(context).ListAsync(new DatasetsSpec())).Select(d => d.Version).Order().ToList();
        versions.ShouldBe([1, 3, 4]); // 1 is used by an adapter; 2 is purged; the newest two stay
    }

    // ---- gate, promotion, rollout, rollback -----------------------------------------------------------------------------

    [Fact]
    public async Task A_candidate_that_fails_the_gate_is_not_promoted_and_stays_a_candidate()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3);
        var dataset = (await Export("acme")).Value;
        var adapter = await Register("acme", dataset.Id, "qwen3-seo-acme-v1");
        await Report("acme", adapter.Id, EvalRoles.Baseline, "qwen3:4b", 0.57);
        await Report("acme", adapter.Id, EvalRoles.Candidate, "qwen3-seo-acme-v1", 0.50);

        var result = await Promote("acme", adapter.Id);

        result.Status.ShouldBe(ResultStatus.Conflict);
        result.Errors.ShouldContain(e => e.Contains("did not pass the gate"));
        (await Adapter("acme", adapter.Id)).Status.ShouldBe(AdapterStatus.Candidate);
        (await ModelOf("acme", "u1")).ShouldBe("qwen3:4b");
    }

    [Fact]
    public async Task A_candidate_without_eval_reports_is_not_promoted()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3);
        var adapter = await Register("acme", (await Export("acme")).Value.Id, "qwen3-seo-acme-v1");

        (await Promote("acme", adapter.Id)).Status.ShouldBe(ResultStatus.Conflict);
    }

    [Fact]
    public async Task A_passing_candidate_is_promoted_to_a_first_share_and_the_rollout_is_sticky()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3);
        var adapter = await PassingCandidate("acme", (await Export("acme")).Value.Id, "qwen3-seo-acme-v1");

        var promoted = await Promote("acme", adapter.Id);

        promoted.IsSuccess.ShouldBeTrue();
        promoted.Value.Status.ShouldBe("active");
        promoted.Value.RolloutPercent.ShouldBe(10);
        var models = new List<string>();
        for (var i = 0; i < 100; i++) models.Add(await ModelOf("acme", $"user-{i}"));
        models.Distinct().Order().ShouldBe(["qwen3-seo-acme-v1", "qwen3:4b"]);
        models.Count(m => m == "qwen3-seo-acme-v1").ShouldBeInRange(2, 25);
        (await ModelOf("acme", "user-7")).ShouldBe(models[7]);
        (await ModelOf("other", "user-7")).ShouldBe("qwen3:4b"); // another tenant never gets it
    }

    [Fact]
    public async Task Rollback_is_one_action_and_restores_the_previous_model_name()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3);
        var dataset = (await Export("acme")).Value;
        var first = await PassingCandidate("acme", dataset.Id, "seo-adapter-v1");
        (await Promote("acme", first.Id)).IsSuccess.ShouldBeTrue();
        await using (var context = _db.For("acme"))
            (await new SetRolloutHandler(new EfRepository<AdapterVersion>(context)).Handle(new SetRolloutCommand(first.Id, 100), default)).IsSuccess.ShouldBeTrue();
        (await ModelOf("acme", "u1")).ShouldBe("seo-adapter-v1");

        // The second adapter is evaluated against the first (the model it replaces), then promoted to 10 %.
        var second = await PassingCandidate("acme", dataset.Id, "seo-adapter-v2", baseline: "seo-adapter-v1");
        var promoted = (await Promote("acme", second.Id)).Value;
        promoted.PreviousModel.ShouldBe("seo-adapter-v1");
        (await Adapter("acme", first.Id)).Status.ShouldBe(AdapterStatus.Retired);

        var rolledBack = await Rollback("acme");

        rolledBack.IsSuccess.ShouldBeTrue();
        rolledBack.Value.ServingModel.ShouldBe("seo-adapter-v1");
        rolledBack.Value.RestoredAdapterId.ShouldBe(first.Id);
        (await Adapter("acme", second.Id)).Status.ShouldBe(AdapterStatus.Retired);
        for (var i = 0; i < 30; i++) (await ModelOf("acme", $"user-{i}")).ShouldBe("seo-adapter-v1");

        // And back to the base model with one more rollback.
        (await Rollback("acme")).Value.ServingModel.ShouldBeNull();
        (await ModelOf("acme", "u1")).ShouldBe("qwen3:4b");
        (await Rollback("acme")).Status.ShouldBe(ResultStatus.Conflict); // nothing left to roll back
    }

    [Fact]
    public async Task Revoking_consent_switches_the_adapter_off_at_once_and_deletes_the_datasets_above_the_new_level()
    {
        await SetConsent("acme", TrainingConsent.Contribute);
        await AddFeedback("acme", 3, TrainingConsent.Contribute);
        var shared = (await Export("acme", "contribute")).Value;
        var own = (await Export("acme")).Value;
        var adapter = await PassingCandidate("acme", own.Id, "qwen3-seo-acme-v1");
        (await Promote("acme", adapter.Id)).IsSuccess.ShouldBeTrue();
        await using (var context = _db.For("acme"))
            await new SetRolloutHandler(new EfRepository<AdapterVersion>(context)).Handle(new SetRolloutCommand(adapter.Id, 100), default);
        (await ModelOf("acme", "u1")).ShouldBe("qwen3-seo-acme-v1");

        await SetConsent("acme", TrainingConsent.OwnAdapter, viaHandler: true); // contribute -> own-adapter
        (await ModelOf("acme", "u1")).ShouldBe("qwen3-seo-acme-v1");
        await using (var context = _db.For("acme"))
            (await new EfRepository<TrainingDataset>(context).ListAsync(new DatasetsSpec())).Select(d => d.Id).ShouldBe([own.Id]);

        await SetConsent("acme", TrainingConsent.None, viaHandler: true);
        (await ModelOf("acme", "u1")).ShouldBe("qwen3:4b");
        await using (var context = _db.For("acme"))
            (await new EfRepository<TrainingDataset>(context).ListAsync(new DatasetsSpec())).ShouldBeEmpty();
        shared.Id.ShouldNotBe(own.Id);
    }

    [Fact]
    public async Task A_dataset_cannot_be_read_after_consent_is_revoked_and_one_in_use_cannot_be_deleted()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3);
        var dataset = (await Export("acme")).Value;
        var adapter = await Register("acme", dataset.Id, "qwen3-seo-acme-v1");

        await using (var context = _db.For("acme"))
            (await new DeleteDatasetHandler(new EfRepository<TrainingDataset>(context), new EfRepository<AdapterVersion>(context)).Handle(new DeleteDatasetCommand(dataset.Id), default))
                .Status.ShouldBe(ResultStatus.Conflict);

        await using (var context = _db.For("acme"))
        {
            var reader = new GetDatasetPartHandler(new EfRepository<TrainingDataset>(context), new EfRepository<AiSettings>(context));
            (await reader.Handle(new GetDatasetPartQuery(dataset.Id, true), default)).IsSuccess.ShouldBeTrue();
        }

        // Withdrawn without going through the settings handler (e.g. an older row): the read refuses.
        await using (var context = _db.For("acme"))
        {
            var settings = new EfRepository<AiSettings>(context);
            var row = (await settings.FirstOrDefaultAsync(new soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications.TenantSettingsSpec()))!;
            row.Update("admin", true, null, [], Start, true, TrainingConsent.None);
            await settings.UpdateAsync(row);
        }

        await using (var context = _db.For("acme"))
        {
            var reader = new GetDatasetPartHandler(new EfRepository<TrainingDataset>(context), new EfRepository<AiSettings>(context));
            (await reader.Handle(new GetDatasetPartQuery(dataset.Id, true), default)).Status.ShouldBe(ResultStatus.Forbidden);
        }

        adapter.Status.ShouldBe("candidate");
    }

    [Fact]
    public async Task An_external_route_is_never_switched_to_an_adapter()
    {
        await SetConsent("acme", TrainingConsent.OwnAdapter);
        await AddFeedback("acme", 3);
        var adapter = await PassingCandidate("acme", (await Export("acme")).Value.Id, "qwen3-seo-acme-v1");
        await Promote("acme", adapter.Id);
        await using var context = _db.For("acme");
        var selector = Substitute.For<IAdapterModelSelector>();
        selector.ModelForAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("qwen3-seo-acme-v1");
        var settings = AiSettings.Default();
        var providers = Substitute.For<IReadRepository<AiProvider>>();
        var external = AiProvider.Create("u1", "OpenAI", ProviderKinds.OpenAi, null, "eu", "gpt-4.1-mini", "gpt-4.1", true, Start);
        external.SetSecret("protected", "sk-test-1234567890", Start);
        providers.FirstOrDefaultAsync(Arg.Any<Ardalis.Specification.ISpecification<AiProvider>>(), Arg.Any<CancellationToken>()).Returns(external);
        var usage = Substitute.For<IReadRepository<AiUsageRecord>>();
        usage.ListAsync(Arg.Any<Ardalis.Specification.ISpecification<AiUsageRecord>>(), Arg.Any<CancellationToken>()).Returns(new List<AiUsageRecord>());
        var repo = Substitute.For<IReadRepository<AiSettings>>();
        settings.Update("admin", false, 1_000_000, [new PolicyChange(Capabilities.Seo, RoutingMode.External, null, 1)], Start);
        repo.FirstOrDefaultAsync(Arg.Any<Ardalis.Specification.ISpecification<AiSettings>>(), Arg.Any<CancellationToken>()).Returns(settings);
        var clients = Substitute.For<IChatClientFactory>();
        clients.Supports(Arg.Any<string>()).Returns(true);

        var route = await new AiRouter(repo, providers, usage, clients, Opts, _clock, selector).RouteAsync(Capabilities.Seo, default, "u1");

        route.Value.External.ShouldBeTrue();
        route.Value.Model.ShouldBe("gpt-4.1");
        await selector.DidNotReceiveWithAnyArgs().ModelForAsync(default!, default!, default);
    }

    // ---- shared adapters ------------------------------------------------------------------------------------------------

    private async Task<Result<AdapterDto>> RegisterShared(string tenant, int datasetId, string serving, IReadOnlyList<string> sources)
    {
        await using var context = _db.For(tenant);
        return await new RegisterAdapterHandler(new EfRepository<TrainingDataset>(context), new EfRepository<AdapterVersion>(context), new EfRepository<AdapterVersion>(context),
            new EfRepository<AiSettings>(context), Who("trainer"), Opts, _clock)
            .Handle(new RegisterAdapterCommand(new RegisterAdapterRequest("seo", datasetId, "qwen3:4b", serving, Sources: sources)), default);
    }

    private async Task<Result<WithdrawalResult>> Withdraw(string tenant, string source)
    {
        await using var context = _db.For(tenant);
        return await new WithdrawSourceHandler(new EfRepository<AdapterVersion>(context), Opts, _clock).Handle(new WithdrawSourceCommand(new WithdrawSourceRequest(source)), default);
    }

    private async Task<DatasetSummary> Contributor(string tenant)
    {
        await SetConsent(tenant, TrainingConsent.Contribute);
        await AddFeedback(tenant, 3, TrainingConsent.Contribute, tenant);
        var dataset = await Export(tenant, "contribute");
        dataset.IsSuccess.ShouldBeTrue(string.Join(",", dataset.Errors));
        return dataset.Value;
    }

    [Fact]
    public async Task A_shared_adapter_serves_contributors_only_and_a_withdrawal_retires_it_at_the_deadline()
    {
        _options.Training.InitialRolloutPercent = 100;
        var acme = await Contributor("acme");
        var globex = await Contributor("globex");
        string[] sources = [acme.ContentHash, globex.ContentHash];
        const string shared = "qwen3-4b-seo-shared-1a2b3c4d";

        // Registered in each contributor on its own dataset; a tenant that does not contribute cannot have it.
        foreach (var (tenant, dataset) in new[] { ("acme", acme), ("globex", globex) })
        {
            var adapter = await RegisterShared(tenant, dataset.Id, shared, sources);
            adapter.IsSuccess.ShouldBeTrue(string.Join(",", adapter.Errors));
            adapter.Value.Kind.ShouldBe("shared");
            adapter.Value.Contributors.ShouldBe(2);
            await Report(tenant, adapter.Value.Id, EvalRoles.Baseline, "qwen3:4b", 0.57);
            await Report(tenant, adapter.Value.Id, EvalRoles.Candidate, shared, 0.65);
            (await Promote(tenant, adapter.Value.Id)).IsSuccess.ShouldBeTrue();
        }

        await SetConsent("initech", TrainingConsent.OwnAdapter);
        await AddFeedback("initech", 3);
        var own = (await Export("initech")).Value;
        (await RegisterShared("initech", own.Id, shared, [own.ContentHash, acme.ContentHash])).Status.ShouldBe(ResultStatus.Forbidden);

        (await ModelOf("acme", "u1")).ShouldBe(shared);
        (await ModelOf("globex", "u1")).ShouldBe(shared);

        // globex withdraws: its contribute dataset is deleted and the shared adapter stops serving it at once.
        await SetConsent("globex", TrainingConsent.OwnAdapter, viaHandler: true);
        (await ModelOf("globex", "u1")).ShouldBe("qwen3:4b");

        // The tool reports it to acme: acme keeps the adapter until the deadline, then the route's own model.
        var withdrawal = await Withdraw("acme", globex.ContentHash);
        withdrawal.IsSuccess.ShouldBeTrue();
        var retireBy = withdrawal.Value.Adapters.ShouldHaveSingleItem().RetireBy;
        retireBy.ShouldBe(_clock.Now.AddDays(14));
        (await Withdraw("acme", globex.ContentHash)).Value.Adapters.Single().RetireBy.ShouldBe(retireBy); // repeating changes nothing
        (await Withdraw("acme", new string('f', 64))).Value.Adapters.ShouldBeEmpty();
        (await Withdraw("acme", "globex")).Status.ShouldBe(ResultStatus.Invalid);

        _clock.Now = _clock.Now.AddDays(13);
        (await ModelOf("acme", "u1")).ShouldBe(shared);
        _clock.Now = _clock.Now.AddDays(2);
        (await ModelOf("acme", "u1")).ShouldBe("qwen3:4b");
    }

    [Fact]
    public async Task A_shared_candidate_a_contributor_withdrew_from_is_not_promoted()
    {
        var acme = await Contributor("acme");
        var other = new string('b', 64);
        var adapter = (await RegisterShared("acme", acme.Id, "qwen3-4b-seo-shared-v2", [acme.ContentHash, other])).Value;
        await Report("acme", adapter.Id, EvalRoles.Baseline, "qwen3:4b", 0.57);
        await Report("acme", adapter.Id, EvalRoles.Candidate, "qwen3-4b-seo-shared-v2", 0.65);

        await Withdraw("acme", other);

        var promoted = await Promote("acme", adapter.Id);
        promoted.Status.ShouldBe(ResultStatus.Conflict);
        promoted.Errors.ShouldContain(e => e.Contains("withdrew"));
    }
}
