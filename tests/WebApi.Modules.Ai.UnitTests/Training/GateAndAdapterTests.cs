using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Training;

public sealed class GateAndAdapterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly GateOptions Gate = new();

    private static TrainingDataset Dataset(int id = 1)
    {
        var d = TrainingDataset.Create("seo", 1, TrainingConsent.OwnAdapter, 3, "{}", "abc", "x\n", "admin", Now);
        return Fakes.WithId(d, id);
    }

    private static AdapterVersion Adapter(int id = 1, string serving = "qwen3-seo-acme-v1") =>
        Fakes.WithId(AdapterVersion.Register("seo", "qwen3:4b", serving, Dataset(), "trainer", Now), id);

    private static Dictionary<string, CultureScores> Scores(double schema = 1, double length = 0.98, double f1 = 0.57, double p95 = 2.6, int n = 32) =>
        new() { ["ar"] = new(n, schema, length, f1, p95), ["en"] = new(n, schema, length, f1, p95) };

    private static EvalRun Run(string role, string model, Dictionary<string, CultureScores> scores, string set = "seo-v1", string hash = "h1") =>
        EvalRun.Report(1, role, model, set, hash, TrainingGate.Serialize(scores), "trainer", Now);

    private static GateResult Evaluate(Dictionary<string, CultureScores> candidate, Dictionary<string, CultureScores>? baseline = null, string hash = "h1",
        string candidateModel = "qwen3-seo-acme-v1", string baselineModel = "qwen3:4b") =>
        TrainingGate.Evaluate(Run(EvalRoles.Baseline, baselineModel, baseline ?? Scores()), Run(EvalRoles.Candidate, candidateModel, candidate, hash: hash),
            Adapter(), "qwen3:4b", Gate);

    [Fact]
    public void A_candidate_that_is_better_everywhere_passes() =>
        Evaluate(Scores(f1: 0.62)).Passed.ShouldBeTrue();

    [Fact]
    public void A_candidate_that_only_matches_the_baseline_does_not_pass_without_the_keyword_gain()
    {
        var result = Evaluate(Scores(f1: 0.58));

        result.Passed.ShouldBeFalse();
        result.Failures.ShouldContain(f => f.Contains("keyword F1"));
    }

    [Fact]
    public void A_regression_in_the_schema_pass_rate_fails_even_when_everything_else_improves()
    {
        var candidate = Scores(f1: 0.7);
        candidate["ar"] = candidate["ar"] with { SchemaPass = 0.9 };

        var result = Evaluate(candidate);

        result.Passed.ShouldBeFalse();
        result.Failures.ShouldHaveSingleItem().ShouldStartWith("ar: schema pass");
    }

    [Fact]
    public void One_culture_getting_worse_fails_the_gate_a_better_average_does_not_save_it()
    {
        var candidate = Scores(f1: 0.7);
        candidate["ar"] = candidate["ar"] with { KeywordF1 = 0.3 };

        Evaluate(candidate).Passed.ShouldBeFalse();
    }

    [Fact]
    public void A_much_slower_candidate_fails() =>
        Evaluate(Scores(f1: 0.7, p95: 2.6 * 1.6)).Failures.ShouldContain(f => f.Contains("p95"));

    [Fact]
    public void Reports_on_different_eval_sets_cannot_be_compared() =>
        Evaluate(Scores(f1: 0.7), hash: "other").Failures.ShouldContain(f => f.Contains("same eval set"));

    [Fact]
    public void An_eval_set_that_is_too_small_fails() =>
        Evaluate(Scores(f1: 0.7, n: 10), Scores(n: 10)).Failures.ShouldContain(f => f.Contains("at least 30"));

    [Fact]
    public void A_missing_culture_or_a_missing_report_fails()
    {
        var candidate = Scores(f1: 0.7);
        candidate.Remove("ar");
        Evaluate(candidate).Passed.ShouldBeFalse();
        TrainingGate.Evaluate(null, Run(EvalRoles.Candidate, "qwen3-seo-acme-v1", Scores()), Adapter(), "qwen3:4b", Gate).Passed.ShouldBeFalse();
    }

    [Fact]
    public void The_baseline_must_be_the_model_being_replaced_and_the_candidate_the_adapter()
    {
        Evaluate(Scores(f1: 0.7), baselineModel: "another-model").Passed.ShouldBeFalse();
        Evaluate(Scores(f1: 0.7), candidateModel: "someone-elses-adapter").Passed.ShouldBeFalse();
    }

    [Fact]
    public void An_adapter_is_a_candidate_and_serves_nobody_until_promoted()
    {
        var adapter = Adapter();

        adapter.Status.ShouldBe(AdapterStatus.Candidate);
        adapter.ModelFor("acme", "u1").ShouldBeNull();
    }

    [Fact]
    public void Promoting_serves_a_share_of_users_sticky_per_user_and_the_rest_keep_the_previous_model()
    {
        var adapter = Adapter();
        adapter.Promote(null, "qwen3:4b", 50, Now);
        var users = Enumerable.Range(0, 400).Select(i => $"user-{i}").ToList();

        var served = users.Where(u => adapter.ModelFor("acme", u) == "qwen3-seo-acme-v1").ToList();

        served.Count.ShouldBeInRange(140, 260); // about half
        users.Where(u => !served.Contains(u)).ShouldAllBe(u => adapter.ModelFor("acme", u) == "qwen3:4b");
        users.ShouldAllBe(u => adapter.ModelFor("acme", u) == adapter.ModelFor("acme", u)); // sticky
        users.Count(u => adapter.ModelFor("other-tenant", u) != adapter.ModelFor("acme", u)).ShouldBeGreaterThan(0); // not the same users in every tenant
    }

    [Fact]
    public void A_wider_rollout_includes_everyone_who_was_in_the_narrower_one()
    {
        var adapter = Adapter();
        adapter.Promote(null, "qwen3:4b", 10, Now);
        var users = Enumerable.Range(0, 500).Select(i => $"user-{i}").ToList();
        var inAtTen = users.Where(u => adapter.InRollout("acme", u)).ToList();

        adapter.SetRollout(50);

        inAtTen.ShouldAllBe(u => adapter.InRollout("acme", u));
        users.Count(u => adapter.InRollout("acme", u)).ShouldBeGreaterThan(inAtTen.Count);
        adapter.SetRollout(100);
        users.ShouldAllBe(u => adapter.ModelFor("acme", u) == "qwen3-seo-acme-v1");
    }

    [Fact]
    public void Only_a_candidate_is_promoted_and_the_rollout_only_widens_in_steps()
    {
        var adapter = Adapter();
        Should.Throw<DomainException>(() => adapter.Promote(null, "qwen3:4b", 33, Now));
        adapter.Promote(null, "qwen3:4b", 10, Now);
        Should.Throw<DomainException>(() => adapter.Promote(null, "qwen3:4b", 10, Now));
        Should.Throw<DomainException>(() => adapter.SetRollout(10));
        Should.Throw<DomainException>(() => adapter.SetRollout(25));
    }

    [Theory]
    [InlineData("01:00-05:00", "2026-12-01T02:30:00Z", true)]
    [InlineData("01:00-05:00", "2026-12-01T05:00:00Z", false)]
    [InlineData("22:00-04:00", "2026-12-01T23:30:00Z", true)]
    [InlineData("22:00-04:00", "2026-12-01T03:59:00Z", true)]
    [InlineData("22:00-04:00", "2026-12-01T12:00:00Z", false)]
    [InlineData("", "2026-12-01T02:00:00Z", false)]
    [InlineData("nonsense", "2026-12-01T02:00:00Z", false)]
    public void The_off_hours_window_is_in_utc_may_pass_midnight_and_empty_means_never(string window, string at, bool open) =>
        TrainingRules.InWindow(window, DateTimeOffset.Parse(at)).ShouldBe(open);
}
