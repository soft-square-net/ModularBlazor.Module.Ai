using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Compose;

/// <summary>Fakes for the compose and analysis tests: no model, Content, Search or studio is called.</summary>
internal static class ComposeFakes
{
    public static readonly CallerCredentials Caller = new("Bearer t", "acme");

    public static PostForAi Post(string title = "Floods hit the delta") => new(7, 4, title, "post.news", 2,
        JsonSerializer.SerializeToElement(new { headline = title }), JsonSerializer.SerializeToElement(new { }),
        ["Heavy rain flooded villages in the delta on Monday.", "Rescue teams evacuated 300 families."]);

    public static ComposeValue Value(string current = "", bool rich = false, RichLevel level = RichLevel.Full, int? max = null, string key = "summary",
        string part = "prop:summary", int version = 4) =>
        new(7, part, key, "Summary", rich, false, max, current, version, level, "Floods hit the delta",
            JsonSerializer.SerializeToElement(new { summary = current }), JsonSerializer.SerializeToElement(new { }), 2);

    public static CapabilityRun Run(IChatClient chat, object request, IJobOutput? output = null, string capability = Capabilities.Compose) => new(
        new AiJob("j1", "acme", "u1", capability, new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:4b", false, null, null), TestClock.Start),
        JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web), Caller, chat, output ?? new Collect(), new UsageTally());

    public sealed class Collect : IJobOutput
    {
        public List<string> Pieces { get; } = [];
        public void Append(string text) => Pieces.Add(text);
    }

    public sealed class Posts(PostForAi? post) : IPostReader
    {
        public Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct) => Task.FromResult(post);
    }

    public sealed class Values(params ComposeValue[] values) : IComposeValues
    {
        public List<(ComposeValue Value, string Text)> Saved { get; } = [];
        public ComposeSaved SaveAnswer { get; set; } = new(ComposeSaveStatus.Saved);
        public string? Code { get; set; }

        public Task<ComposeTargets> ReadAsync(int postId, string part, string? key, CallerCredentials caller, CancellationToken ct)
        {
            var found = values.Where(v => v.Part == part && (key is null || v.Key == key)).ToList();
            return Task.FromResult(found.Count == 0 ? new ComposeTargets([], Code ?? "no-text", "No such value.") : new ComposeTargets(found));
        }

        public Task<ComposeSaved> SaveAsync(ComposeValue value, string text, CallerCredentials caller, CancellationToken ct)
        {
            Saved.Add((value, text));
            return Task.FromResult(SaveAnswer);
        }
    }

    public sealed class Grounding(params GroundingPassage[] passages) : IGroundingSource
    {
        public GroundingQuery? Asked { get; private set; }
        public bool Throw { get; set; }

        public Task<IReadOnlyList<GroundingPassage>> PassagesAsync(GroundingQuery query, CallerCredentials caller, CancellationToken ct)
        {
            Asked = query;
            return Throw ? throw new ModuleUnavailableException("Search is away.") : Task.FromResult<IReadOnlyList<GroundingPassage>>(passages);
        }
    }

    /// <summary>Streams its pieces one by one (like a model), recording the messages and options it was asked with.</summary>
    public sealed class Streaming(params string[] pieces) : IChatClient
    {
        public List<ChatMessage> Asked { get; } = [];
        public ChatOptions? Options { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, string.Concat(pieces))));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Asked.AddRange(messages);
            Options = options;
            foreach (var piece in pieces)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return new ChatResponseUpdate(ChatRole.Assistant, piece);
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    /// <summary>A model that writes one piece and then waits until it is cancelled (to test cancelling).</summary>
    public sealed class Endless : IChatClient
    {
        public TaskCompletionSource FirstPiece { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, """{"text":"First words """);
            FirstPiece.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
