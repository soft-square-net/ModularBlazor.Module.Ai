using System.Text.Json;
using Ardalis.Result;
using Ardalis.Specification;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.WebApi.Contracts.Live;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.SharedKernel;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Jobs;

/// <summary>
/// The real job runner with a stub capability whose local answer fails validation, a fake model factory and a fake provider: the
/// one external try after a failed check happens only when the job may escalate (<c>ai.escalate</c>) and the router agrees (policy
/// <c>local-then-external</c>, lock off, key, region, budget). Each attempt is metered, the external one with its cost.
/// </summary>
public sealed class EscalationRunnerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    private readonly List<AiUsageRecord> _usage = [];
    private readonly List<(bool External, string Model)> _calls = [];
    private readonly AiOptions _options = new() { Ollama = { Endpoint = "http://ollama:11434", ChatModel = "qwen3:8b" } };
    private AiSettings _settings = AiSettings.Default();
    private bool _externalThrows;
    private bool _localInvalid = true;

    private void Policy(bool localOnly = false, RoutingMode mode = RoutingMode.LocalThenExternal, string regions = "", long? budget = 1_000_000)
    {
        _settings = AiSettings.Default();
        _settings.Update("admin", localOnly, budget, [new PolicyChange(Capabilities.Seo, mode, null, 7)], Now, allowedRegions: regions.Length == 0 ? null : regions.Split(','));
    }

    private static AiProvider Provider()
    {
        var provider = AiProvider.Create("admin", "OpenAI", ProviderKinds.OpenAi, null, "eu", "gpt-4.1-mini", "gpt-4.1", true, Now);
        typeof(EntityBase<int>).GetProperty("Id")!.SetValue(provider, 7);
        provider.SetSecret("cipher", "sk-test-1234567890", Now);
        provider.SetPrices(2m, 8m, "usd", Now);
        return provider;
    }

    private async Task<(AiJob Job, AiJobResult? Result)> RunAsync(bool mayEscalate, Func<bool, bool>? invalid = null)
    {
        var provider = Provider();
        var settings = Substitute.For<IReadRepository<AiSettings>>();
        settings.FirstOrDefaultAsync(Arg.Any<ISpecification<AiSettings>>(), Arg.Any<CancellationToken>()).Returns(_ => _settings);
        var providers = Substitute.For<IReadRepository<AiProvider>>();
        providers.FirstOrDefaultAsync(Arg.Any<ISpecification<AiProvider>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<ISpecification<AiProvider>>().IsSatisfiedBy(provider) ? provider : null);
        var past = Substitute.For<IReadRepository<AiUsageRecord>>();
        past.ListAsync(Arg.Any<ISpecification<AiUsageRecord>>(), Arg.Any<CancellationToken>()).Returns(_ => _usage.Where(u => u.External).ToList());
        var records = Substitute.For<IRepository<AiUsageRecord>>();
        records.AddAsync(Arg.Do<AiUsageRecord>(r => _usage.Add(r)), Arg.Any<CancellationToken>()).Returns(call => Task.FromResult(call.Arg<AiUsageRecord>()));

        var clients = Substitute.For<IChatClientFactory>();
        clients.Supports(Arg.Any<string>()).Returns(true);
        clients.Create(Arg.Any<RouteDecision>(), Arg.Any<string>()).Returns(call => new Marker(call.Arg<RouteDecision>()));

        var directory = Substitute.For<ITenantDirectory>();
        directory.Find("acme").Returns(new TenantInfo("acme", "acme", TenantStatus.Active, [], "", ""));
        var clock = new Fixed(Now);

        var services = new ServiceCollection();
        services.AddSingleton(directory);
        services.AddSingleton(Substitute.For<ITenantScopeInitializer>());
        services.AddSingleton(Substitute.For<ILiveNotifier>());
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(Options.Create(_options));
        services.AddSingleton(clients);
        services.AddSingleton(settings);
        services.AddSingleton(providers);
        services.AddSingleton(past);
        services.AddSingleton(records);
        services.AddScoped<AiRouter>();
        services.AddScoped<IAiCapability>(_ => new Stub(this, invalid ?? (external => !external && _localInvalid)));
        await using var provider2 = services.BuildServiceProvider();

        var queue = new ChannelJobQueue(Options.Create(_options));
        var runner = new AiJobRunner(queue, provider2, new PriorityModelGate(2), clients, Options.Create(_options), clock, NullLogger<AiJobRunner>.Instance);
        var router = provider2.CreateScope().ServiceProvider.GetRequiredService<AiRouter>();
        var route = await router.RouteAsync(Capabilities.Seo, default);
        var job = new AiJob("j1", "acme", "u1", Capabilities.Seo, route.Value, Now, mayEscalate);
        queue.TryEnqueue(new AiJobWork(job, JsonSerializer.SerializeToElement(new { postId = 1 }), new CallerCredentials("Bearer t", "acme"))).ShouldBeTrue();

        await runner.StartAsync(default);
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(default);
        return (job, job.Result);
    }

    [Fact]
    public async Task A_failed_local_check_escalates_once_when_the_job_may_and_the_policy_allows_and_both_attempts_are_metered()
    {
        Policy();

        var (job, result) = await RunAsync(mayEscalate: true);

        job.Status.ShouldBe(JobStatuses.Done);
        _calls.ShouldBe([(false, "qwen3:8b"), (true, "gpt-4.1")]);
        result!.Escalated.ShouldBeTrue();
        result.External.ShouldBeTrue();
        result.ServedBy.ShouldBe("openai:gpt-4.1");
        result.Issues.ShouldBeEmpty();
        result.Note.ShouldContain("Escalated to openai:gpt-4.1");
        _usage.Count.ShouldBe(2);
        _usage[0].External.ShouldBeFalse();
        _usage[0].Outcome.ShouldBe(UsageOutcomes.Invalid);
        _usage[0].Trigger.ShouldBe(UsageTriggers.Route);
        _usage[0].Cost.ShouldBeNull();
        _usage[1].External.ShouldBeTrue();
        _usage[1].Trigger.ShouldBe(UsageTriggers.Escalation);
        _usage[1].InputTokens.ShouldBe(1_000);
        _usage[1].Cost.ShouldBe((1_000 * 2m + 200 * 8m) / 1_000_000m);
        _usage[1].Currency.ShouldBe("USD");
    }

    [Fact]
    public async Task Without_the_permission_the_local_answer_stays_and_no_external_call_is_made()
    {
        Policy();

        var (job, result) = await RunAsync(mayEscalate: false);

        job.Status.ShouldBe(JobStatuses.Done);
        _calls.ShouldBe([(false, "qwen3:8b")]);
        result!.Escalated.ShouldBeFalse();
        result.External.ShouldBeFalse();
        result.Issues.ShouldNotBeEmpty();
        _usage.ShouldHaveSingleItem().External.ShouldBeFalse();
    }

    [Fact]
    public async Task The_local_only_lock_wins_over_permission_and_policy_and_the_reason_is_in_the_note()
    {
        Policy(localOnly: true);

        var (_, result) = await RunAsync(mayEscalate: true);

        _calls.ShouldBe([(false, "qwen3:8b")]);
        result!.Escalated.ShouldBeFalse();
        result.Note.ShouldContain("Not escalated");
        result.Note.ShouldContain("local-only lock");
        _usage.Any(u => u.External).ShouldBeFalse();
    }

    [Fact]
    public async Task A_local_policy_never_escalates_even_for_a_permitted_job()
    {
        Policy(mode: RoutingMode.Local);

        await RunAsync(mayEscalate: true);

        _calls.ShouldBe([(false, "qwen3:8b")]);
    }

    [Fact]
    public async Task A_region_the_tenant_does_not_allow_or_a_spent_budget_stops_the_escalation()
    {
        Policy(regions: "me");
        var (_, regionResult) = await RunAsync(mayEscalate: true);
        regionResult!.Note.ShouldContain("allowed regions");
        _calls.ShouldBe([(false, "qwen3:8b")]);

        _calls.Clear();
        _usage.Clear();
        Policy(budget: 100);
        _usage.Add(AiUsageRecord.Create("u0", Capabilities.Seo, ProviderKinds.OpenAi, 7, "gpt-4.1", true, 80, 40, TimeSpan.Zero, UsageOutcomes.Ok, Now));
        var (_, budgetResult) = await RunAsync(mayEscalate: true);
        budgetResult!.Note.ShouldContain("budget used up");
        _calls.ShouldBe([(false, "qwen3:8b")]);
    }

    [Fact]
    public async Task A_valid_local_answer_is_never_escalated()
    {
        Policy();
        _localInvalid = false;

        var (_, result) = await RunAsync(mayEscalate: true);

        _calls.ShouldBe([(false, "qwen3:8b")]);
        result!.Escalated.ShouldBeFalse();
        _usage.ShouldHaveSingleItem().Outcome.ShouldBe(UsageOutcomes.Ok);
    }

    [Fact]
    public async Task When_the_external_try_fails_the_local_answer_stays_and_the_failed_call_is_still_metered()
    {
        Policy();
        _externalThrows = true;

        var (job, result) = await RunAsync(mayEscalate: true);

        job.Status.ShouldBe(JobStatuses.Done);
        result!.Escalated.ShouldBeFalse();
        result.ServedBy.ShouldBe("ollama:qwen3:8b");
        result.Note.ShouldContain("external try failed");
        result.Issues.ShouldNotBeEmpty();
        _usage.Select(u => (u.External, u.Outcome)).ShouldBe([(false, UsageOutcomes.Invalid), (true, UsageOutcomes.Failed)]);
    }

    private sealed class Fixed(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Stands for the model of a route, so the stub capability can tell which one it was given.</summary>
    private sealed class Marker(RouteDecision route) : IChatClient
    {
        public RouteDecision Route { get; } = route;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class Stub(EscalationRunnerTests test, Func<bool, bool> invalid) : IAiCapability
    {
        public string Key => Capabilities.Seo;
        public ModelPriority Priority => ModelPriority.Structured;

        public Task<CapabilityOutcome> RunAsync(CapabilityRun run, CancellationToken ct)
        {
            var route = ((Marker)run.Chat).Route;
            test._calls.Add((route.External, route.Model));
            if (route.External && test._externalThrows) throw new HttpRequestException("down");
            run.Usage.Add(new UsageDetails { InputTokenCount = route.External ? 1_000 : 400, OutputTokenCount = route.External ? 200 : 80 });
            var bad = invalid(route.External);
            return Task.FromResult(new CapabilityOutcome([], bad ? [new AiIssue("invalid", "too long", "/content/description")] : [], bad));
        }
    }
}
