using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Escalation;

/// <summary>An <c>azure-openai</c> provider: its endpoint, its API version (defaulted, checked, only for Azure) and its key like the others.</summary>
public sealed class AzureProviderTests
{
    private static AiProvider Azure(string? apiVersion = null, string? endpoint = "https://contoso-test.openai.azure.com") =>
        AiProvider.Create("u1", "Azure", ProviderKinds.AzureOpenAi, endpoint, "eu", "gpt-4o-mini-deploy", null, true, TestClock.Start, apiVersion);

    [Fact]
    public void A_new_azure_provider_without_an_api_version_gets_the_default()
    {
        var provider = Azure();

        provider.ApiVersion.ShouldBe(AiProvider.DefaultAzureApiVersion);
        provider.IsLocal.ShouldBeFalse();
        provider.ChatModel.ShouldBe("gpt-4o-mini-deploy");
    }

    [Theory]
    [InlineData("2025-01-01-preview")]
    [InlineData(" 2024-06-01 ")]
    public void A_dated_or_preview_api_version_is_kept(string version) =>
        Azure(version).ApiVersion.ShouldBe(version.Trim());

    [Theory]
    [InlineData("latest")]
    [InlineData("2024-10-21&x=1")]
    [InlineData("24-10-21")]
    public void A_malformed_api_version_is_refused(string version) =>
        Should.Throw<DomainException>(() => Azure(version));

    [Fact]
    public void An_azure_provider_needs_its_endpoint() =>
        Should.Throw<DomainException>(() => Azure(endpoint: null));

    [Fact]
    public void Only_an_azure_provider_has_an_api_version()
    {
        Should.Throw<DomainException>(() =>
            AiProvider.Create("u1", "OpenAI", ProviderKinds.OpenAi, null, null, "gpt-4.1", null, true, TestClock.Start, "2024-10-21"));
        AiProvider.Create("u1", "OpenAI", ProviderKinds.OpenAi, null, null, "gpt-4.1", null, true, TestClock.Start).ApiVersion.ShouldBeNull();
    }

    [Fact]
    public void An_update_changes_the_api_version_and_an_empty_one_returns_to_the_default()
    {
        var provider = Azure("2024-06-01");

        provider.Update("Azure", "https://contoso-test.openai.azure.com", "eu", "d", null, true, TestClock.Start, "2025-01-01-preview");
        provider.ApiVersion.ShouldBe("2025-01-01-preview");
        provider.Update("Azure", "https://contoso-test.openai.azure.com", "eu", "d", null, true, TestClock.Start, "");
        provider.ApiVersion.ShouldBe(AiProvider.DefaultAzureApiVersion);
    }

    [Fact]
    public void Its_key_is_stored_like_the_others_write_only_with_the_last_four_shown()
    {
        var provider = Azure();

        provider.SetSecret("cipher-text", "azure-test-key-0000WXYZ", TestClock.Start);

        provider.HasSecret.ShouldBeTrue();
        provider.ProtectedSecret.ShouldBe("cipher-text");
        provider.SecretHint.ShouldBe("WXYZ");
    }
}
