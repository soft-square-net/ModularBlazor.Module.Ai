using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Core;

public sealed class AiProviderTests
{
    [Fact]
    public void A_key_is_kept_encrypted_and_shown_only_by_its_last_four_characters()
    {
        var provider = Fakes.OpenAi(1, withKey: false);

        provider.SetSecret("cipher", "  sk-abcdefghijWXYZ ", TestClock.Start);

        provider.ProtectedSecret.ShouldBe("cipher");
        provider.SecretHint.ShouldBe("WXYZ");
        provider.HasSecret.ShouldBeTrue();
        provider.Version.ShouldBe(1);
    }

    [Fact]
    public void A_short_key_shows_no_characters()
    {
        var provider = Fakes.OpenAi(1, withKey: false);
        provider.SetSecret("cipher", "abc12345", TestClock.Start);
        provider.SecretHint.ShouldBe("****");
    }

    [Fact]
    public void Clearing_the_key_forgets_it()
    {
        var provider = Fakes.OpenAi(1);
        provider.ClearSecret(TestClock.Start);
        provider.HasSecret.ShouldBeFalse();
        provider.SecretHint.ShouldBeNull();
    }

    [Fact]
    public void A_local_provider_takes_no_key()
    {
        Should.Throw<DomainException>(() => Fakes.Ollama(1).SetSecret("cipher", "sk-123456789", TestClock.Start));
    }

    [Theory]
    [InlineData(ProviderKinds.Ollama, null)]
    [InlineData(ProviderKinds.AzureOpenAi, "")]
    [InlineData(ProviderKinds.OpenAi, "ftp://example.com")]
    [InlineData("anthropic-ish", "https://example.com")]
    public void Kinds_and_endpoints_are_checked(string kind, string? endpoint)
    {
        Should.Throw<DomainException>(() =>
            AiProvider.Create("u1", "P", kind, endpoint, null, "model", null, true, TestClock.Start));
    }

    [Fact]
    public void The_structured_model_serves_structured_capabilities_when_set()
    {
        var provider = Fakes.OpenAi(1);
        provider.ModelFor(structured: true).ShouldBe("gpt-4.1");
        provider.ModelFor(structured: false).ShouldBe("gpt-4.1-mini");
        Fakes.Ollama(2).ModelFor(structured: true).ShouldBe("qwen3:14b");
    }
}

public sealed class AiSettingsTests
{
    [Fact]
    public void A_tenant_starts_local_only_with_every_capability_local()
    {
        var settings = AiSettings.Default();
        settings.LocalOnly.ShouldBeTrue();
        settings.MonthlyExternalTokenBudget.ShouldBeNull();
        settings.PolicyFor(Capabilities.Seo).Mode.ShouldBe(RoutingMode.Local);
    }

    [Fact]
    public void An_external_mode_needs_its_provider()
    {
        Should.Throw<DomainException>(() => AiSettings.Default().Update("u1", false, 10,
            [new PolicyChange(Capabilities.Seo, RoutingMode.External, null, null)], TestClock.Start));
    }

    [Fact]
    public void A_capability_has_one_policy_and_must_be_known()
    {
        Should.Throw<DomainException>(() => AiSettings.Default().Update("u1", true, null,
            [new PolicyChange(Capabilities.Seo, RoutingMode.Local, null, null), new PolicyChange(Capabilities.Seo, RoutingMode.Off, null, null)],
            TestClock.Start));
        Should.Throw<DomainException>(() => AiSettings.Default().Update("u1", true, null,
            [new PolicyChange("poetry", RoutingMode.Local, null, null)], TestClock.Start));
    }

    [Fact]
    public void A_budget_is_never_negative()
    {
        Should.Throw<DomainException>(() => AiSettings.Default().Update("u1", true, -1, [], TestClock.Start));
    }

    [Fact]
    public void Updating_replaces_the_policies()
    {
        var settings = AiSettings.Default();
        settings.Update("u1", false, 100, [new PolicyChange(Capabilities.Seo, RoutingMode.External, null, 7),
            new PolicyChange(Capabilities.Compose, RoutingMode.Off, null, null)], TestClock.Start);
        settings.Update("u2", false, 100, [new PolicyChange(Capabilities.Seo, RoutingMode.Local, 3, null)], TestClock.Start);

        settings.Policies.Count.ShouldBe(1);
        settings.PolicyFor(Capabilities.Seo).LocalProviderId.ShouldBe(3);
        settings.PolicyFor(Capabilities.Compose).Mode.ShouldBe(RoutingMode.Local);
        settings.Version.ShouldBe(2);
        settings.UpdatedBy.ShouldBe("u2");
    }

    [Fact]
    public void Forgetting_a_provider_drops_it_from_the_policies_and_external_modes_fall_back_to_local()
    {
        var settings = AiSettings.Default();
        settings.Update("u1", false, 100, [new PolicyChange(Capabilities.Seo, RoutingMode.External, 3, 7),
            new PolicyChange(Capabilities.Analyze, RoutingMode.Local, 3, null)], TestClock.Start);

        settings.ForgetProvider(7, TestClock.Start);

        settings.PolicyFor(Capabilities.Seo).Mode.ShouldBe(RoutingMode.Local);
        settings.PolicyFor(Capabilities.Seo).ExternalProviderId.ShouldBeNull();
        settings.PolicyFor(Capabilities.Seo).LocalProviderId.ShouldBe(3);

        settings.ForgetProvider(3, TestClock.Start);
        settings.PolicyFor(Capabilities.Analyze).LocalProviderId.ShouldBeNull();
        settings.Version.ShouldBe(3);
    }
}
