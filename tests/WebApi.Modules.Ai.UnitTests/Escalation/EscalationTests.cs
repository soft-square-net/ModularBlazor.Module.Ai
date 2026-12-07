using Ardalis.Specification;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Escalation;

/// <summary>
/// An escalation to an external provider happens only under the tenant's policy and with the caller's permission: the router's
/// refusals (policy, lock, key, region, budget) and the job starter's (<c>ai.escalate</c>), for a Deep review and for the single
/// external try after a failed check.
/// </summary>
public sealed class EscalationTests
{
    private readonly IReadRepository<AiSettings> _settings = Substitute.For<IReadRepository<AiSettings>>();
    private readonly IReadRepository<AiProvider> _providers = Substitute.For<IReadRepository<AiProvider>>();
    private readonly IReadRepository<AiUsageRecord> _usage = Substitute.For<IReadRepository<AiUsageRecord>>();
    private readonly IChatClientFactory _clients = Substitute.For<IChatClientFactory>();
    private readonly IAccessScopes _access = Substitute.For<IAccessScopes>();
    private readonly IAiJobStore _jobs = Substitute.For<IAiJobStore>();
    private readonly IAiJobQueue _queue = Substitute.For<IAiJobQueue>();
    private readonly AiOptions _options = new() { Ollama = { Endpoint = "http://ollama:11434", ChatModel = "qwen3:8b" } };
    private readonly List<AiProvider> _known = [];
    private readonly List<AiUsageRecord> _used = [];

    public EscalationTests()
    {
        _clients.Supports(Arg.Any<string>()).Returns(true);
        _providers.FirstOrDefaultAsync(Arg.Any<ISpecification<AiProvider>>(), Arg.Any<CancellationToken>())
            .Returns(call => _known.FirstOrDefault(p => call.Arg<ISpecification<AiProvider>>().IsSatisfiedBy(p)));
        _usage.ListAsync(Arg.Any<ISpecification<AiUsageRecord>>(), Arg.Any<CancellationToken>()).Returns(_ => _used.ToList());
        _access.UserId.Returns("u1");
        _access.HasPermissionAsync(AiPermissions.Escalate, Arg.Any<CancellationToken>()).Returns(true);
        _queue.TryEnqueue(Arg.Any<AiJobWork>()).Returns(true);
    }

    private AiRouter Router() => new(_settings, _providers, _usage, _clients, Options.Create(_options), new TestClock());

    private JobStarter Starter() => new(Router(), _jobs, _queue, _access, new TestTenant("acme"), new TestClock());

    private static readonly CallerCredentials Caller = new("Bearer t", "acme");

    private void Tenant(bool localOnly, long? budget, RoutingMode mode, string regions = "", string capability = Capabilities.Seo)
    {
        var settings = AiSettings.Default();
        settings.Update("u1", localOnly, budget, [new PolicyChange(capability, mode, null, mode == RoutingMode.Local ? null : 7)], TestClock.Start,
            allowedRegions: regions.Length == 0 ? null : regions.Split(','));
        _settings.FirstOrDefaultAsync(Arg.Any<ISpecification<AiSettings>>(), Arg.Any<CancellationToken>()).Returns(settings);
    }

    [Fact]
    public async Task With_policy_lock_off_a_key_a_region_and_budget_the_escalation_is_allowed_and_priced()
    {
        var provider = Fakes.OpenAi(7);
        provider.SetPrices(2.5m, 10m, "eur", TestClock.Start);
        _known.Add(provider);
        Tenant(localOnly: false, 1_000_000, RoutingMode.LocalThenExternal, regions: "eu");

        var route = await Router().EscalationAsync(Capabilities.Seo, default);

        route.IsSuccess.ShouldBeTrue();
        route.Value.External.ShouldBeTrue();
        route.Value.ServedBy.ShouldBe("openai:gpt-4.1");
        route.Value.Currency.ShouldBe("EUR");
        route.Value.CostOf(1_000_000, 100_000).ShouldBe(2.5m + 1m);
    }

    [Fact]
    public async Task An_azure_provider_escalates_under_the_same_rules_and_its_route_carries_the_api_version()
    {
        var azure = Fakes.WithId(AiProvider.Create("u1", "Azure", ProviderKinds.AzureOpenAi, "https://contoso-test.openai.azure.com", "eu",
            "chat-deploy", "structured-deploy", true, TestClock.Start, "2025-01-01-preview"), 7);
        azure.SetSecret("protected", "azure-test-key-1234", TestClock.Start);
        _known.Add(azure);
        Tenant(localOnly: false, 1_000_000, RoutingMode.LocalThenExternal, regions: "eu");

        var route = await Router().EscalationAsync(Capabilities.Seo, default);

        route.IsSuccess.ShouldBeTrue();
        route.Value.Kind.ShouldBe(ProviderKinds.AzureOpenAi);
        route.Value.Model.ShouldBe("structured-deploy");
        route.Value.ApiVersion.ShouldBe("2025-01-01-preview");

        Tenant(localOnly: true, 1_000_000, RoutingMode.LocalThenExternal, regions: "eu");
        (await Router().EscalationAsync(Capabilities.Seo, default)).Status.ShouldBe(Ardalis.Result.ResultStatus.Forbidden);
    }

    [Fact]
    public async Task The_local_only_lock_refuses_an_escalation_and_nothing_is_served_locally_instead()
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: true, 1_000_000, RoutingMode.LocalThenExternal);

        var route = await Router().EscalationAsync(Capabilities.Seo, default);

        route.Status.ShouldBe(ResultStatus.Forbidden);
        route.Errors.ShouldContain(e => e.Contains("local-only lock"));
    }

    [Theory]
    [InlineData(RoutingMode.Local)]
    [InlineData(RoutingMode.Off)]
    public async Task A_policy_that_does_not_allow_an_external_provider_refuses_an_escalation(RoutingMode mode)
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: false, 1_000_000, mode);

        (await Router().EscalationAsync(Capabilities.Seo, default)).Status.ShouldBe(ResultStatus.Forbidden);
    }

    [Theory]
    [InlineData("no-key", "no API key")]
    [InlineData("disabled", "unavailable")]
    [InlineData("no-budget", "no external budget")]
    [InlineData("spent", "budget used up")]
    [InlineData("region", "allowed regions")]
    [InlineData("unknown-region", "region is unknown")]
    public async Task An_escalation_the_provider_budget_or_region_cannot_serve_is_refused_with_the_reason(string problem, string reason)
    {
        var provider = problem == "unknown-region" ? WithoutRegion() : Fakes.OpenAi(7, enabled: problem != "disabled", withKey: problem != "no-key");
        _known.Add(provider);
        if (problem == "spent")
            _used.Add(AiUsageRecord.Create("u1", Capabilities.Seo, ProviderKinds.OpenAi, 7, "gpt-4.1", true, 600, 500, TimeSpan.FromSeconds(1),
                UsageOutcomes.Ok, TestClock.Start));
        Tenant(localOnly: false, problem == "no-budget" ? null : 1_000, RoutingMode.LocalThenExternal,
            regions: problem is "region" ? "me" : problem is "unknown-region" ? "eu" : "");

        var route = await Router().EscalationAsync(Capabilities.Seo, default);

        route.Status.ShouldBe(ResultStatus.Forbidden);
        route.Errors.ShouldContain(e => e.Contains(reason));
    }

    [Fact]
    public async Task The_residency_rule_also_keeps_a_policys_external_route_local()
    {
        _known.Add(Fakes.OpenAi(7)); // region eu
        Tenant(localOnly: false, 1_000, RoutingMode.External, regions: "me");

        var route = await Router().RouteAsync(Capabilities.Seo, default);

        route.Value.External.ShouldBeFalse();
        route.Value.Note.ShouldContain("allowed regions");
    }

    [Fact]
    public async Task A_deep_review_without_the_escalate_permission_is_refused_before_any_route_is_looked_up()
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: false, 1_000_000, RoutingMode.External);
        _access.HasPermissionAsync(AiPermissions.Escalate, Arg.Any<CancellationToken>()).Returns(false);

        var started = await Starter().StartDeepReviewAsync(Capabilities.Seo, new { postId = 1 }, Caller, default);

        started.Status.ShouldBe(ResultStatus.Forbidden);
        _queue.DidNotReceive().TryEnqueue(Arg.Any<AiJobWork>());
        await _settings.DidNotReceive().FirstOrDefaultAsync(Arg.Any<ISpecification<AiSettings>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_deep_review_under_the_lock_is_refused_not_served_locally()
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: true, 1_000_000, RoutingMode.External);

        var started = await Starter().StartDeepReviewAsync(Capabilities.Seo, new { postId = 1 }, Caller, default);

        started.Status.ShouldBe(ResultStatus.Forbidden);
        _queue.DidNotReceive().TryEnqueue(Arg.Any<AiJobWork>());
    }

    [Fact]
    public async Task A_deep_review_with_permission_and_policy_queues_an_external_job_marked_as_one()
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: false, 1_000_000, RoutingMode.LocalThenExternal);
        AiJobWork? queued = null;
        _queue.TryEnqueue(Arg.Do<AiJobWork>(w => queued = w)).Returns(true);

        var started = await Starter().StartDeepReviewAsync(Capabilities.Seo, new { postId = 1 }, Caller, default);

        started.IsSuccess.ShouldBeTrue();
        started.Value.ServedBy.ShouldBe("openai:gpt-4.1");
        queued!.Job.Route.External.ShouldBeTrue();
        queued.Job.Trigger.ShouldBe(UsageTriggers.DeepReview);
        queued.Job.MayEscalate.ShouldBeFalse(); // already external: nothing further to escalate to
    }

    [Theory]
    [InlineData(RoutingMode.LocalThenExternal, true, true)]
    [InlineData(RoutingMode.LocalThenExternal, false, false)] // no ai.escalate: the local answer stays whatever it is
    [InlineData(RoutingMode.Local, true, false)]
    public async Task A_job_may_escalate_only_under_local_then_external_and_with_the_permission(RoutingMode mode, bool permitted, bool mayEscalate)
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: false, 1_000_000, mode);
        _access.HasPermissionAsync(AiPermissions.Escalate, Arg.Any<CancellationToken>()).Returns(permitted);

        var started = await Starter().StartJobAsync(Capabilities.Seo, new { postId = 1 }, Caller, default);

        started.IsSuccess.ShouldBeTrue();
        started.Value.Route.External.ShouldBeFalse();
        started.Value.MayEscalate.ShouldBe(mayEscalate);
        started.Value.Trigger.ShouldBe(UsageTriggers.Route);
    }

    [Fact]
    public async Task Only_the_studio_capabilities_have_a_deep_review()
    {
        var started = await new StartDeepReviewHandler(Starter()).Handle(
            new StartDeepReviewCommand(Capabilities.Format, System.Text.Json.JsonSerializer.SerializeToElement(new { }), Caller), default);

        started.Status.ShouldBe(ResultStatus.Invalid);
    }

    private static AiProvider WithoutRegion() =>
        Fakes.WithId(AiProvider.Create("u1", "Compatible", ProviderKinds.OpenAiCompatible, "http://gw:8080/v1", null, "m", null, true, TestClock.Start), 7)
            .Also(p => p.SetSecret("protected", "sk-test-1234567890", TestClock.Start));
}

internal static class AlsoExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}

/// <summary>A resolved tenant, for the use cases that read the current tenant.</summary>
internal sealed class TestTenant(string id) : ITenantContext
{
    public TenantInfo? Tenant { get; } = new(id, id, TenantStatus.Active, [], "", "");
    public string? ResolvedBy => "test";
}
