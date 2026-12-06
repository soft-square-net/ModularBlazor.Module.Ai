using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.UseCases.Safety;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Safety;

public sealed class RedactionTests
{
    [Theory]
    [InlineData("Write to mona.said@news.example.org today", "Write to [email] today")]
    [InlineData("Call +20 100 123 4567 now", "Call [number] now")]
    [InlineData("Call 0100-123-4567 now", "Call [number] now")]
    [InlineData("الهاتف ٠١٠٠١٢٣٤٥٦٧ الآن", "الهاتف [number] الآن")]
    [InlineData("Card 4111 1111 1111 1111 expired", "Card [number] expired")]
    [InlineData("Pay DE89 3704 0044 0532 0130 00 please", "Pay [account] please")]
    [InlineData("key sk-proj-ABCDEFGHIJKLMNOP12 leaked", "key [secret] leaked")]
    [InlineData("Authorization: Bearer abcdefghijklmnop1234", "Authorization: [secret]")]
    [InlineData("see https://user:pw@host.example/a?x=1&token=abc123 here", "see https://[secret]@host.example/a?x=1&token=[secret] here")]
    public void Personal_identifiers_and_secrets_are_replaced_by_a_label(string text, string expected) =>
        Redaction.Redact(text).ShouldBe(expected);

    [Theory]
    [InlineData("The 2026 budget of 12,500 dollars was voted 214 to 90 on 3 December.")]
    [InlineData("وصل ٣٠٠ شخص إلى الميناء عام ٢٠٢٦")]
    [InlineData("")]
    public void Ordinary_numbers_and_text_are_left_alone(string text) => Redaction.Redact(text).ShouldBe(text);

    [Fact]
    public void Redaction_keeps_the_roles_and_every_message_of_a_request() 
    {
        var redacted = RedactionHelper.Messages(
            new ChatMessage(ChatRole.System, "Rules for mona@x.org"),
            new ChatMessage(ChatRole.User, "Phone +20 100 123 4567"));

        redacted.Select(m => m.Role).ShouldBe([ChatRole.System, ChatRole.User]);
        redacted.Select(m => m.Text).ShouldBe(["Rules for [email]", "Phone [number]"]);
    }
}

/// <summary>Redaction as the external client applies it to messages (the wrapper itself is checked end to end in the integration tests).</summary>
internal static class RedactionHelper
{
    public static IReadOnlyList<ChatMessage> Messages(params ChatMessage[] messages) =>
        [.. messages.Select(m => new ChatMessage(m.Role, Redaction.Redact(m.Text)))];
}
