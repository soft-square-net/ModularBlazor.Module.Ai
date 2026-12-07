using System.Text.Json;
using Ardalis.Result;
using soft.square.net.WebApi.Contracts.Security;
using soft.square.net.WebApi.SharedKernel;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;
using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;
using soft.square.net.WebApi.Modules.Ai.IntegrationTests.Data;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Feedback;

/// <summary>
/// Feedback on real EF (SQLite): what is recorded, in which shape, under which consent, for how long, and who can read it
/// back (only the tenant's own few-shot examples). Nothing is recorded when the tenant has feedback off.
/// </summary>
public sealed class FeedbackTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly AiDatabase _db = new();
    private readonly Clock _clock = new(Start);
    private readonly AiOptions _options = new();
    private readonly InMemoryJobStore _jobs;

    public FeedbackTests() => _jobs = new InMemoryJobStore(Options.Create(_options), _clock);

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

    private static IAccessScopes Who(string user)
    {
        var access = Substitute.For<IAccessScopes>();
        access.UserId.Returns(user);
        return access;
    }

    private async Task Configure(string tenant, bool learn = true, TrainingConsent consent = TrainingConsent.None)
    {
        await using var context = _db.For(tenant);
        var settings = AiSettings.Default();
        settings.Update("admin", true, null, [], Start, learn, consent);
        await new EfRepository<AiSettings>(context).AddAsync(settings);
    }

    /// <summary>A finished job with one values suggestion (SEO of a post kind), as the runner leaves it.</summary>
    private AiJob Job(string tenant, string user, string patchId = "p1", bool external = false, string culture = "en", string input = "Floods hit the coast")
    {
        var route = new RouteDecision(external ? "openai" : "ollama", null, "http://x", external ? "gpt-4.1" : "qwen3:8b", external, null, null);
        var job = new AiJob(Guid.NewGuid().ToString("N"), tenant, user, Capabilities.Seo, route, _clock.Now);
        var set = JsonSerializer.SerializeToElement(new { description = "Heavy rain flooded the coast.", title = "Floods" });
        var patch = new SuggestionPatch(patchId, PatchTargets.Values, 5, 3, Values: new ValuesPatch("seo", null, "post.news", 2, culture, set, set));
        job.Complete(new AiJobResult([patch], [], route.ServedBy, null, External: external)
        {
            Context = new FeedbackContext("post.news", culture, input, FeedbackShape.Hash(input), PostId: 5)
        }, _clock.Now);
        _jobs.Add(job);
        return job;
    }

    private RecordFeedbackHandler Recorder(string tenant, string user, AiDbContext context) =>
        new(_jobs, Who(user), new Tenant(tenant), new EfRepository<AiSettings>(context), new EfRepository<AiFeedback>(context),
            Options.Create(_options), _clock);

    private async Task<Result<FeedbackResult>> Record(string tenant, string user, AiJob job, string decision, object? final, string patch = "p1")
    {
        await using var context = _db.For(tenant);
        var request = new FeedbackRequest(job.Id, patch, decision, final is null ? null : JsonSerializer.SerializeToElement(final));
        return await Recorder(tenant, user, context).Handle(new RecordFeedbackCommand(request), default);
    }

    private async Task<List<AiFeedback>> All(string tenant)
    {
        await using var context = _db.For(tenant);
        return await new EfRepository<AiFeedback>(context).ListAsync(new ExpiredFeedbackSpec(null));
    }

    [Fact]
    public async Task An_applied_suggestion_is_accepted_when_the_final_values_equal_the_draft_whatever_their_key_order()
    {
        await Configure("acme", consent: TrainingConsent.OwnAdapter);
        var job = Job("acme", "u1");

        var result = await Record("acme", "u1", job, FeedbackDecisions.Applied, new { title = "Floods", description = "Heavy rain flooded the coast." });

        result.Value.ShouldBe(new FeedbackResult(true, FeedbackDispositions.Accepted, null));
        var saved = (await All("acme")).ShouldHaveSingleItem();
        saved.Disposition.ShouldBe("accepted");
        saved.Capability.ShouldBe("seo");
        saved.Target.ShouldBe("values");
        saved.PostKind.ShouldBe("post.news");
        saved.Culture.ShouldBe("en");
        saved.InputSummary.ShouldBe("Floods hit the coast");
        saved.InputHash.Length.ShouldBe(64);
        saved.PostId.ShouldBe(5); // the post, so an export can read its whole text again (the text itself is not kept)
        saved.ServedBy.ShouldBe("ollama:qwen3:8b");
        saved.External.ShouldBeFalse();
        saved.Final.ShouldBe(saved.Draft);
        saved.ExpiresAt.ShouldBe(Start.AddDays(365));
    }

    [Fact]
    public async Task The_draft_comes_from_the_job_and_never_from_the_client_so_an_edit_is_an_edit()
    {
        await Configure("acme");
        var job = Job("acme", "u1");

        var result = await Record("acme", "u1", job, FeedbackDecisions.Applied, new { title = "Floods", description = "Rain flooded the coast, thousands fled." });

        result.Value.Disposition.ShouldBe("edited");
        var saved = (await All("acme")).ShouldHaveSingleItem();
        saved.Draft.ShouldContain("Heavy rain flooded the coast.");
        saved.Final.ShouldContain("thousands fled");
    }

    [Fact]
    public async Task A_dismissed_suggestion_is_rejected_with_no_final_values()
    {
        await Configure("acme");
        var job = Job("acme", "u1");

        (await Record("acme", "u1", job, FeedbackDecisions.Rejected, null)).Value.Disposition.ShouldBe("rejected");

        (await All("acme")).ShouldHaveSingleItem().Final.ShouldBeNull();
    }

    [Fact]
    public async Task Nothing_is_recorded_when_the_tenant_has_feedback_off()
    {
        await Configure("acme", learn: false);
        var job = Job("acme", "u1");

        var result = await Record("acme", "u1", job, FeedbackDecisions.Applied, new { title = "Floods", description = "x" });

        result.Value.ShouldBe(new FeedbackResult(false, null, "off"));
        (await All("acme")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Training_consent_needs_feedback_to_be_recorded_so_a_tenant_cannot_train_on_nothing()
    {
        var settings = AiSettings.Default();
        Should.Throw<DomainException>(() => settings.Update("admin", true, null, [], Start, learnFromFeedback: false, TrainingConsent.OwnAdapter));
    }

    [Fact]
    public async Task The_consent_in_force_at_capture_stays_on_the_record_when_the_tenant_changes_it_later()
    {
        await Configure("acme", consent: TrainingConsent.Contribute);
        await Record("acme", "u1", Job("acme", "u1"), FeedbackDecisions.Applied, new { title = "Floods", description = "Heavy rain flooded the coast." });

        await using (var context = _db.For("acme"))
        {
            var repository = new EfRepository<AiSettings>(context);
            var settings = (await repository.FirstOrDefaultAsync(new soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications.TenantSettingsSpec()))!;
            settings.Update("admin", true, null, [], Start, true, TrainingConsent.None);
            await repository.UpdateAsync(settings);
        }

        (await All("acme")).ShouldHaveSingleItem().ConsentAtCapture.ShouldBe(TrainingConsent.Contribute);
    }

    [Fact]
    public async Task A_suggestion_an_external_provider_wrote_is_marked_so_training_tools_can_tell_teacher_pairs_apart()
    {
        await Configure("acme");
        await Record("acme", "u1", Job("acme", "u1", external: true), FeedbackDecisions.Applied, new { title = "Floods", description = "Heavy rain flooded the coast." });

        var saved = (await All("acme")).ShouldHaveSingleItem();
        saved.External.ShouldBeTrue();
        saved.ServedBy.ShouldBe("openai:gpt-4.1");
    }

    [Fact]
    public async Task Only_the_jobs_own_user_can_report_on_it_and_a_suggestion_is_recorded_once()
    {
        await Configure("acme");
        var job = Job("acme", "u1");

        (await Record("acme", "u2", job, FeedbackDecisions.Rejected, null)).Status.ShouldBe(ResultStatus.NotFound);
        (await Record("other", "u1", job, FeedbackDecisions.Rejected, null)).Status.ShouldBe(ResultStatus.NotFound);
        (await Record("acme", "u1", job, FeedbackDecisions.Rejected, null, patch: "nope")).Status.ShouldBe(ResultStatus.NotFound);
        (await Record("acme", "u1", job, FeedbackDecisions.Rejected, null)).Value.Recorded.ShouldBeTrue();
        (await Record("acme", "u1", job, FeedbackDecisions.Applied, new { title = "x", description = "y" })).Value.Reason.ShouldBe("already-recorded");

        (await All("acme")).Count.ShouldBe(1);
        (await All("other")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Bad_requests_are_invalid()
    {
        await Configure("acme");
        var job = Job("acme", "u1");

        (await Record("acme", "u1", job, "maybe", null)).Status.ShouldBe(ResultStatus.Invalid);
        (await Record("acme", "u1", job, FeedbackDecisions.Applied, null)).Status.ShouldBe(ResultStatus.Invalid);
    }

    [Fact]
    public async Task Records_expire_after_the_retention_and_the_next_record_of_the_tenant_purges_them()
    {
        await Configure("acme");
        _options.FeedbackRetentionDays = 30;
        await Record("acme", "u1", Job("acme", "u1", "old"), FeedbackDecisions.Rejected, null, patch: "old");
        _clock.Now = Start.AddDays(31);

        await Record("acme", "u1", Job("acme", "u1", "new"), FeedbackDecisions.Rejected, null, patch: "new");

        (await All("acme")).ShouldHaveSingleItem().PatchId.ShouldBe("new");
    }

    [Fact]
    public async Task A_retention_of_zero_keeps_records_until_the_tenant_deletes_them()
    {
        await Configure("acme");
        _options.FeedbackRetentionDays = 0;
        await Record("acme", "u1", Job("acme", "u1"), FeedbackDecisions.Rejected, null);
        _clock.Now = Start.AddDays(4000);

        var saved = (await All("acme")).ShouldHaveSingleItem();
        saved.ExpiresAt.ShouldBeNull();

        await using var context = _db.For("acme");
        (await new DeleteFeedbackHandler(new EfRepository<AiFeedback>(context)).Handle(new DeleteFeedbackCommand(), default)).Value.ShouldBe(1);
        (await All("acme")).ShouldBeEmpty();
    }

    private async Task Keep(string tenant, string input, string final, bool reject = false)
    {
        var job = Job(tenant, "u1", Guid.NewGuid().ToString("N")[..8], input: input);
        var patch = job.Result!.Patches[0].Id;
        _clock.Now += TimeSpan.FromMinutes(1);
        await Record(tenant, "u1", job, reject ? FeedbackDecisions.Rejected : FeedbackDecisions.Applied,
            reject ? null : new { title = "T", description = final }, patch);
    }

    private TenantFeedbackExamples Examples(AiDbContext context) =>
        new(new EfRepository<AiFeedback>(context), new EfRepository<AiSettings>(context), Options.Create(_options), _clock);

    [Fact]
    public async Task Few_shot_examples_are_the_tenants_kept_pairs_nearest_to_the_input_and_never_rejected_ones_or_another_tenants()
    {
        await Configure("acme");
        await Configure("other");
        await Keep("acme", "Budget vote in parliament tonight", "Parliament votes on the budget.");
        await Keep("acme", "Floods hit the northern coast", "Floods hit the northern coast; thousands flee.");
        await Keep("acme", "Floods hit the coast again, rejected", "never used", reject: true);
        await Keep("other", "Floods hit the coast", "another tenant's secret");
        _options.FewShotExamples = 1;

        await using var context = _db.For("acme");
        var examples = await Examples(context).ForAsync(Capabilities.Seo, PatchTargets.Values, "en", "post.news", "Floods on the coast", default);

        var example = examples.ShouldHaveSingleItem();
        example.Input.ShouldBe("Floods hit the northern coast");
        example.Output.ShouldContain("thousands flee");
        example.Output.ShouldNotContain("secret");
    }

    [Fact]
    public async Task Few_shot_examples_are_not_used_when_feedback_is_off_or_the_limit_is_zero()
    {
        await Configure("acme");
        await Keep("acme", "Floods hit the coast", "Floods.");

        _options.FewShotExamples = 0;
        await using (var context = _db.For("acme"))
            (await Examples(context).ForAsync(Capabilities.Seo, PatchTargets.Values, "en", "post.news", "Floods", default)).ShouldBeEmpty();

        _options.FewShotExamples = 2;
        await using (var context = _db.For("acme"))
        {
            var repository = new EfRepository<AiSettings>(context);
            var settings = (await repository.FirstOrDefaultAsync(new soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications.TenantSettingsSpec()))!;
            settings.Update("admin", true, null, [], Start, learnFromFeedback: false);
            await repository.UpdateAsync(settings);
        }

        await using (var context = _db.For("acme"))
            (await Examples(context).ForAsync(Capabilities.Seo, PatchTargets.Values, "en", "post.news", "Floods", default)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Few_shot_examples_skip_expired_records_and_other_cultures()
    {
        await Configure("acme");
        _options.FeedbackRetentionDays = 10;
        await Keep("acme", "Floods hit the coast", "Floods.");
        _clock.Now = Start.AddDays(11);

        await using var context = _db.For("acme");
        (await Examples(context).ForAsync(Capabilities.Seo, PatchTargets.Values, "en", "post.news", "Floods", default)).ShouldBeEmpty();
        (await Examples(context).ForAsync(Capabilities.Seo, PatchTargets.Values, "ar", "post.news", "Floods", default)).ShouldBeEmpty();
    }
}
