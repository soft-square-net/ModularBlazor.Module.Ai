using Ardalis.Specification;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Routing;

public sealed class AiRouterTests
{
    private readonly IReadRepository<AiSettings> _settings = Substitute.For<IReadRepository<AiSettings>>();
    private readonly IReadRepository<AiProvider> _providers = Substitute.For<IReadRepository<AiProvider>>();
    private readonly IReadRepository<AiUsageRecord> _usage = Substitute.For<IReadRepository<AiUsageRecord>>();
    private readonly IChatClientFactory _clients = Substitute.For<IChatClientFactory>();
    private readonly AiOptions _options = new() { Ollama = { Endpoint = "http://ollama:11434/", ChatModel = "qwen3:8b", StructuredModel = "qwen3:14b" } };
    private readonly List<AiProvider> _known = [];
    private readonly List<AiUsageRecord> _used = [];

    public AiRouterTests()
    {
        _clients.Supports(Arg.Any<string>()).Returns(true);
        _providers.FirstOrDefaultAsync(Arg.Any<ISpecification<AiProvider>>(), Arg.Any<CancellationToken>())
            .Returns(call => _known.FirstOrDefault(p => call.Arg<ISpecification<AiProvider>>().IsSatisfiedBy(p)));
        _usage.ListAsync(Arg.Any<ISpecification<AiUsageRecord>>(), Arg.Any<CancellationToken>())
            .Returns(_ => _used.ToList());
    }

    private AiRouter Router() => new(_settings, _providers, _usage, _clients, Options.Create(_options), new TestClock());

    private void Tenant(bool localOnly, long? budget, params PolicyChange[] policies)
    {
        var settings = AiSettings.Default();
        settings.Update("u1", localOnly, budget, policies, TestClock.Start);
        _settings.FirstOrDefaultAsync(Arg.Any<ISpecification<AiSettings>>(), Arg.Any<CancellationToken>()).Returns(settings);
    }

    [Fact]
    public async Task A_tenant_nobody_configured_is_served_by_the_operators_ollama_with_the_structured_model()
    {
        var route = await Router().RouteAsync(Capabilities.Seo, default);

        route.IsSuccess.ShouldBeTrue();
        route.Value.Kind.ShouldBe(ProviderKinds.Ollama);
        route.Value.ProviderId.ShouldBeNull();
        route.Value.Endpoint.ShouldBe("http://ollama:11434");
        route.Value.Model.ShouldBe("qwen3:14b");
        route.Value.External.ShouldBeFalse();
        route.Value.Note.ShouldBeNull();
    }

    [Fact]
    public async Task Chat_capabilities_use_the_chat_model()
    {
        var route = await Router().RouteAsync(Capabilities.Compose, default);
        route.Value.Model.ShouldBe("qwen3:8b");
    }

    [Fact]
    public async Task An_unknown_capability_is_invalid()
    {
        (await Router().RouteAsync("poetry", default)).Status.ShouldBe(ResultStatus.Invalid);
    }

    [Fact]
    public async Task A_capability_turned_off_is_refused()
    {
        Tenant(localOnly: true, null, new PolicyChange(Capabilities.Seo, RoutingMode.Off, null, null));
        (await Router().RouteAsync(Capabilities.Seo, default)).Status.ShouldBe(ResultStatus.Forbidden);
    }

    [Fact]
    public async Task The_local_only_lock_wins_over_an_external_policy()
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: true, 1_000_000, new PolicyChange(Capabilities.Seo, RoutingMode.External, null, 7));

        var route = await Router().RouteAsync(Capabilities.Seo, default);

        route.Value.External.ShouldBeFalse();
        route.Value.Kind.ShouldBe(ProviderKinds.Ollama);
        route.Value.Note.ShouldBe("local-only lock");
    }

    [Fact]
    public async Task The_format_capability_is_structured_and_kept_local_by_the_lock()
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: true, 1_000_000, new PolicyChange(Capabilities.Format, RoutingMode.External, null, 7));

        var route = await Router().RouteAsync(Capabilities.Format, default);

        route.Value.External.ShouldBeFalse();
        route.Value.Model.ShouldBe("qwen3:14b");
        route.Value.Note.ShouldBe("local-only lock");

        Tenant(localOnly: true, null, new PolicyChange(Capabilities.Format, RoutingMode.Off, null, null));
        (await Router().RouteAsync(Capabilities.Format, default)).Status.ShouldBe(ResultStatus.Forbidden);
    }

    [Fact]
    public async Task An_external_policy_with_the_lock_off_and_budget_left_goes_external()
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: false, 1_000_000, new PolicyChange(Capabilities.Seo, RoutingMode.External, null, 7));

        var route = await Router().RouteAsync(Capabilities.Seo, default);

        route.Value.External.ShouldBeTrue();
        route.Value.ProviderId.ShouldBe(7);
        route.Value.Model.ShouldBe("gpt-4.1");
        route.Value.ProtectedSecret.ShouldBe("protected");
        route.Value.ServedBy.ShouldBe("openai:gpt-4.1");
    }

    [Theory]
    [InlineData("no-key", "external provider has no API key")]
    [InlineData("disabled", "external provider unavailable")]
    [InlineData("unsupported", "provider kind 'openai' is not available in this version")]
    [InlineData("no-budget", "no external budget")]
    [InlineData("spent", "external budget used up")]
    public async Task An_external_route_that_cannot_be_used_falls_back_to_local_and_says_why(string problem, string note)
    {
        _known.Add(Fakes.OpenAi(7, enabled: problem != "disabled", withKey: problem != "no-key"));
        if (problem == "unsupported") _clients.Supports(ProviderKinds.OpenAi).Returns(false);
        if (problem == "spent")
            _used.Add(AiUsageRecord.Create("u1", Capabilities.Seo, ProviderKinds.OpenAi, 7, "gpt-4.1", true, 600, 500,
                TimeSpan.FromSeconds(1), UsageOutcomes.Ok, TestClock.Start));
        Tenant(localOnly: false, problem == "no-budget" ? null : 1_000, new PolicyChange(Capabilities.Seo, RoutingMode.External, null, 7));

        var route = await Router().RouteAsync(Capabilities.Seo, default);

        route.Value.External.ShouldBeFalse();
        route.Value.Note.ShouldBe(note);
    }

    [Fact]
    public async Task A_local_then_external_policy_is_served_locally_without_escalating()
    {
        _known.Add(Fakes.OpenAi(7));
        Tenant(localOnly: false, 1_000_000, new PolicyChange(Capabilities.Seo, RoutingMode.LocalThenExternal, null, 7));

        var route = await Router().RouteAsync(Capabilities.Seo, default);

        route.Value.External.ShouldBeFalse();
        route.Value.Note.ShouldBeNull();
    }

    [Fact]
    public async Task The_policys_local_provider_is_used_when_it_names_one()
    {
        _known.Add(Fakes.Ollama(3));
        Tenant(localOnly: true, null, new PolicyChange(Capabilities.Seo, RoutingMode.Local, 3, null));

        var route = await Router().RouteAsync(Capabilities.Seo, default);

        route.Value.ProviderId.ShouldBe(3);
        route.Value.Endpoint.ShouldBe("http://gpu:11434");
        route.Value.Model.ShouldBe("qwen3:14b");
    }

    [Fact]
    public async Task A_disabled_local_provider_falls_back_to_the_operators_ollama()
    {
        _known.Add(Fakes.Ollama(3, enabled: false));
        Tenant(localOnly: true, null, new PolicyChange(Capabilities.Seo, RoutingMode.Local, 3, null));

        var route = await Router().RouteAsync(Capabilities.Seo, default);

        route.Value.ProviderId.ShouldBeNull();
        route.Value.Note.ShouldBe("local provider unavailable");
    }

    [Fact]
    public async Task Without_any_local_model_the_call_is_unavailable()
    {
        _options.Ollama.Endpoint = "";
        (await Router().RouteAsync(Capabilities.Seo, default)).Status.ShouldBe(ResultStatus.Unavailable);
    }
}
