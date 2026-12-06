using Microsoft.Extensions.AI;
using OllamaSharp.Models.Chat;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers;

/// <summary>
/// Switches off the reasoning of thinking models (Qwen3 and the like) in the request itself (<c>think: false</c>): the first
/// words of a streamed text arrive at once, and no reasoning leaks into the answer. The prompts also carry <c>/no_think</c>
/// and the compose stream still filters <c>&lt;think&gt;</c> blocks, for servers and models that ignore the flag. A model
/// that cannot think ignores it. Also compiled into the eval tool, so the eval runs the same request as production.
/// </summary>
public sealed class NoThinkChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(messages, Without(options), cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(messages, Without(options), cancellationToken);

    private static ChatOptions Without(ChatOptions? options)
    {
        options = options?.Clone() ?? new ChatOptions();
        var make = options.RawRepresentationFactory;
        options.RawRepresentationFactory = client => make?.Invoke(client) is ChatRequest request ? Off(request) : Off(new ChatRequest());
        return options;
    }

    private static ChatRequest Off(ChatRequest request)
    {
        request.Think = false;
        return request;
    }
}
