using Ardalis.Specification;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Usage;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Escalation;

public sealed class SettingsPricingTests
{
    [Fact]
    public void Regions_are_normalised_and_an_unknown_region_is_refused_once_a_rule_exists()
    {
        var settings = AiSettings.Default();
        settings.AllowsRegion(null).ShouldBeTrue(); // no rule yet
        settings.Update("u1", false, null, [], TestClock.Start, allowedRegions: [" EU ", "me", "eu", ""]);

        settings.RegionList.ShouldBe(["eu", "me"]);
        settings.AllowsRegion("EU").ShouldBeTrue();
        settings.AllowsRegion("us").ShouldBeFalse();
        settings.AllowsRegion(null).ShouldBeFalse();
        settings.AllowsRegion("  ").ShouldBeFalse();
    }

    [Fact]
    public void A_new_tenant_learns_from_feedback_with_no_training_consent_and_the_lock_on()
    {
        var settings = AiSettings.Default();
        settings.LearnFromFeedback.ShouldBeTrue();
        settings.TrainingConsent.ShouldBe(TrainingConsent.None);
        settings.LocalOnly.ShouldBeTrue();
        settings.RegionList.ShouldBeEmpty();
    }

    [Fact]
    public void Consent_needs_learning_on_and_must_be_a_known_value()
    {
        var settings = AiSettings.Default();
        Should.Throw<DomainException>(() => settings.Update("u1", true, null, [], TestClock.Start, learnFromFeedback: false, TrainingConsent.Contribute));
        Should.Throw<DomainException>(() => settings.Update("u1", true, null, [], TestClock.Start, trainingConsent: (TrainingConsent)9));
        settings.Update("u1", true, null, [], TestClock.Start, learnFromFeedback: false);
        settings.LearnFromFeedback.ShouldBeFalse();
    }

    [Fact]
    public void Prices_turn_tokens_into_cost_for_external_providers_only()
    {
        var openai = Fakes.OpenAi(7);
        openai.CostOf(1_000, 1_000).ShouldBeNull(); // no prices set: unknown, not zero

        openai.SetPrices(2.5m, 10m, " eur ", TestClock.Start);
        openai.Currency.ShouldBe("EUR");
        openai.CostOf(2_000_000, 500_000).ShouldBe(5m + 5m);

        var ollama = Fakes.Ollama(3);
        ollama.CostOf(5_000, 5_000).ShouldBeNull();
    }

    [Theory]
    [InlineData(-1, 1, "USD")]
    [InlineData(1, 100_001, "USD")]
    [InlineData(1, 1, "DOLLAR")]
    [InlineData(1, 1, "U5D")]
    public void A_price_or_currency_out_of_range_is_refused(double input, double output, string currency) =>
        Should.Throw<DomainException>(() => Fakes.OpenAi(7).SetPrices((decimal)input, (decimal)output, currency, TestClock.Start));

    [Fact]
    public async Task The_usage_page_shows_external_cost_per_currency_and_counts_calls_nobody_priced()
    {
        var records = new List<AiUsageRecord>
        {
            AiUsageRecord.Create("u1", "seo", "ollama", null, "qwen3:8b", false, 400, 80, TimeSpan.FromSeconds(2), UsageOutcomes.Invalid, TestClock.Start),
            AiUsageRecord.Create("u1", "seo", "openai", 7, "gpt-4.1", true, 1_000, 200, TimeSpan.FromSeconds(3), UsageOutcomes.Ok, TestClock.Start,
                0.0036m, "USD", UsageTriggers.Escalation),
            AiUsageRecord.Create("u2", "seo", "openai", 7, "gpt-4.1", true, 2_000, 400, TimeSpan.FromSeconds(4), UsageOutcomes.Ok, TestClock.Start,
                0.0072m, "USD", UsageTriggers.DeepReview),
            AiUsageRecord.Create("u2", "compose", "openai-compatible", 8, "llama", true, 100, 100, TimeSpan.FromSeconds(1), UsageOutcomes.Ok, TestClock.Start),
            AiUsageRecord.Create("u2", "compose", "openai", 9, "gpt-5", true, 1_000_000, 0, TimeSpan.FromSeconds(1), UsageOutcomes.Ok, TestClock.Start,
                2m, "EUR")
        };
        var usage = Substitute.For<IReadRepository<AiUsageRecord>>();
        usage.ListAsync(Arg.Any<ISpecification<AiUsageRecord>>(), Arg.Any<CancellationToken>()).Returns(records);

        var summary = (await new GetUsageHandler(usage, new TestClock()).Handle(new GetUsageQuery(null, null), default)).Value;

        summary.ExternalCalls.ShouldBe(4);
        summary.UnpricedExternalCalls.ShouldBe(1);
        summary.ExternalTokens.ShouldBe(1_200 + 2_400 + 200 + 1_000_000);
        summary.ExternalCost!.Select(c => (c.Currency, c.Cost)).ShouldBe([("EUR", 2m), ("USD", 0.0108m)]);
        var seoGpt = summary.Lines.Single(l => l.Model == "gpt-4.1");
        seoGpt.Calls.ShouldBe(2);
        seoGpt.Escalations.ShouldBe(2);
        seoGpt.Cost.ShouldBe(0.0108m);
        seoGpt.Currency.ShouldBe("USD");
        summary.Lines.Single(l => l.Model == "qwen3:8b").Cost.ShouldBeNull();
        summary.Lines.Single(l => l.Model == "llama").Cost.ShouldBeNull();
    }
}
