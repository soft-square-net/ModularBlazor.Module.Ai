using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Concepts;

/// <summary>The <c>keywords</c> capability, with a scripted model and a fake Keywords: no model or server is called.</summary>
public sealed class KeywordsCapabilityTests
{
    private static readonly PostForAi EnglishPost = new(7, 12, "Floods in Alexandria", "post", 3,
        JsonDocument.Parse("{}").RootElement, JsonDocument.Parse("{}").RootElement,
        ["Heavy rain flooded streets in Alexandria on Monday, the Egyptian Meteorological Authority said."])
    {
        Translations = new Dictionary<string, IReadOnlyList<string>> { ["ar"] = ["أغرقت الأمطار الغزيرة شوارع الإسكندرية يوم الاثنين."] }
    };

    private static readonly PostForAi ArabicPost = new(8, 3, "سيول في الإسكندرية", "post", 3,
        JsonDocument.Parse("{}").RootElement, JsonDocument.Parse("{}").RootElement,
        ["أغرقت الأمطار الغزيرة شوارع الإسكندرية يوم الاثنين، بحسب الهيئة العامة للأرصاد الجوية."]);

    [Fact]
    public async Task English_names_become_the_tenants_concepts_or_new_names()
    {
        var chat = new ScriptedChat("""
            { "concepts": [
                { "name": "Alexandria", "type": "Place", "fit": "about", "reason": "named in the headline", "score": 0.9 },
                { "name": "Egyptian Meteorological Authority", "type": "Organization", "fit": "mentions", "reason": "quoted", "score": 0.6 },
                { "name": "Floods", "type": "Thing", "fit": "keywords", "reason": "the subject", "score": 0.8 }
            ] }
            """);
        var matcher = new Matcher([
            new TermMatch("Alexandria", true, [new ConceptMatch(41, "Alexandria", "Place", "alexandria", 1.0)]),
            new TermMatch("Floods", false, [new ConceptMatch(9, "Flood", "Thing", "flood", 0.7)])
        ]);

        var outcome = await Capability(EnglishPost, matcher).RunAsync(Run(chat, new ConceptsRequest(7, "en", [], [], 10)), CancellationToken.None);

        outcome.Invalid.ShouldBeFalse();
        var patch = outcome.Patches.Single();
        patch.Target.ShouldBe(PatchTargets.Concepts);
        patch.BaseVersion.ShouldBe(12);
        var concepts = patch.Concepts!;
        concepts.Culture.ShouldBe("en");
        concepts.Matched.ShouldBeTrue();
        concepts.Suggestions.Select(s => s.Name).ShouldBe(["Alexandria", "Floods", "Egyptian Meteorological Authority"]);

        var alexandria = concepts.Suggestions[0];
        alexandria.ConceptId.ShouldBe("41");
        alexandria.Fit.ShouldBe("about");
        alexandria.Reason.ShouldBe("named in the headline");

        // Like a concept, but not that very name: a new name, with the similar concept for the create dialog.
        var floods = concepts.Suggestions[1];
        floods.ConceptId.ShouldBeNull();
        floods.Similar!.Single().Id.ShouldBe(9);

        var authority = concepts.Suggestions[2];
        authority.ConceptId.ShouldBeNull();
        authority.Type.ShouldBe("Organization");
        authority.Fit.ShouldBe("mentions");

        matcher.Asked.Single().Language.ShouldBe("en");
        matcher.Callers.Single().Authorization.ShouldBe("Bearer t");
    }

    [Fact]
    public async Task The_model_reads_the_post_in_both_languages_and_names_in_the_language_asked()
    {
        var chat = new ScriptedChat("""{ "concepts": [ { "name": "Alexandria", "type": "Place", "fit": "about", "reason": "r", "score": 0.9 } ] }""");

        await Capability(EnglishPost, new Matcher(null)).RunAsync(Run(chat, new ConceptsRequest(7, "en", [], [], 10)), CancellationToken.None);

        var messages = chat.Asked.Single();
        messages[0].Text.ShouldContain("Write every name in English");
        var user = messages[1].Text;
        user.ShouldContain("Heavy rain flooded streets in Alexandria");
        user.ShouldContain("[Translation (ar)]");
        user.ShouldContain("أغرقت الأمطار الغزيرة شوارع الإسكندرية");
        chat.Options.Single()!.ResponseFormat.ShouldBeOfType<ChatResponseFormatJson>();
    }

    [Fact]
    public async Task Arabic_names_are_matched_in_Arabic()
    {
        var chat = new ScriptedChat("""
            ```json
            { "concepts": [
                { "name": "الإسكندرية", "type": "Place", "fit": "about", "reason": "في العنوان", "score": 0.95 },
                { "name": "الهيئة العامة للأرصاد الجوية", "type": "Organization", "fit": "mentions", "reason": "مصدر الخبر", "score": 0.5 },
                { "name": "السيول", "type": "Thing", "fit": "keywords", "reason": "موضوع الخبر", "score": 0.7 }
            ] }
            ```
            """);
        var matcher = new Matcher([
            new TermMatch("الإسكندرية", true, [new ConceptMatch(41, "الإسكندرية", "Place", "alexandria", 1.0)]),
            new TermMatch("السيول", true, [new ConceptMatch(9, "سيول", "Thing", "floods", 0.95)])
        ]);

        var outcome = await Capability(ArabicPost, matcher)
            .RunAsync(Run(chat, new ConceptsRequest(8, "ar", Chosen: ["9"], Dismissed: [], Take: 10)), CancellationToken.None);

        chat.Asked.Single()[0].Text.ShouldContain("Write every name in Modern Standard Arabic");
        matcher.Asked.Single().Language.ShouldBe("ar");
        matcher.Asked.Single().Terms.ShouldBe(["الإسكندرية", "السيول", "الهيئة العامة للأرصاد الجوية"]);

        var concepts = outcome.Patches.Single().Concepts!;
        concepts.Culture.ShouldBe("ar");
        // The post already carries concept 9 (السيول), so it is left out.
        concepts.Suggestions.Select(s => s.Name).ShouldBe(["الإسكندرية", "الهيئة العامة للأرصاد الجوية"]);
        concepts.Suggestions[0].ConceptId.ShouldBe("41");
        concepts.Suggestions[0].Reason.ShouldBe("في العنوان");
        concepts.Suggestions[1].ConceptId.ShouldBeNull();
        concepts.Suggestions[1].Type.ShouldBe("Organization");
    }

    [Fact]
    public async Task Without_Keywords_every_name_is_new()
    {
        var chat = new ScriptedChat("""{ "concepts": [ { "name": "Alexandria", "type": "Place", "fit": "about", "reason": "r", "score": 0.9 } ] }""");

        var outcome = await Capability(EnglishPost, new Matcher(null)).RunAsync(Run(chat, new ConceptsRequest(7, "en", [], [], 10)), CancellationToken.None);

        var concepts = outcome.Patches.Single().Concepts!;
        concepts.Matched.ShouldBeFalse();
        concepts.Suggestions.Single().ConceptId.ShouldBeNull();
        concepts.Suggestions.Single().Similar.ShouldBeNull();
    }

    [Fact]
    public async Task An_answer_that_is_not_a_list_is_asked_once_more_then_reported_invalid()
    {
        var chat = new ScriptedChat("I think the post is about Alexandria.");
        var matcher = new Matcher(null);

        var outcome = await Capability(EnglishPost, matcher).RunAsync(Run(chat, new ConceptsRequest(7, "en", [], [], 10)), CancellationToken.None);

        chat.Asked.Count.ShouldBe(2);
        chat.Asked[1].Last().Text.ShouldContain("not one JSON object");
        outcome.Invalid.ShouldBeTrue();
        outcome.Patches.ShouldBeEmpty();
        matcher.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_post_the_caller_cannot_read_fails_the_job()
    {
        var capability = new KeywordsCapability(new Reader(null), new Matcher(null), Options.Create(new AiOptions()));

        await Should.ThrowAsync<CapabilityException>(() =>
            capability.RunAsync(Run(new ScriptedChat("{}"), new ConceptsRequest(7, "en", [], [], 10)), CancellationToken.None));
    }

    [Fact]
    public void Parse_cleans_the_models_concepts()
    {
        var parsed = KeywordsCapability.Parse("""
            { "concepts": [
                { "name": "  Cairo ", "type": "city", "fit": "ABOUT", "reason": "<b>headline</b>", "score": 0.4 },
                { "name": "cairo", "type": "Place", "fit": "about", "reason": "dup", "score": 0.9 },
                { "name": "", "type": "Place", "fit": "about", "reason": "empty", "score": 0.9 },
                { "name": "Nile", "type": "Place", "fit": "elsewhere", "reason": "", "score": 7 },
                { "name": "Egypt", "type": "Place", "fit": "mentions" }
            ], "other": 1 }
            """);

        parsed.ShouldNotBeNull();
        parsed.Select(p => p.Name).ShouldBe(["Nile", "Egypt", "Cairo"]);
        parsed[0].Score.ShouldBe(1);
        parsed[0].Fit.ShouldBe("keywords");
        parsed[0].Reason.ShouldBeNull();
        parsed[1].Score.ShouldBe(0.5);
        parsed[2].Type.ShouldBe("Thing");
        parsed[2].Fit.ShouldBe("about");
        parsed[2].Reason.ShouldBe("headline");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("""{ "concepts": "Cairo" }""")]
    [InlineData("""{ "names": [] }""")]
    public void Parse_refuses_what_is_not_a_list_of_concepts(string answer) => KeywordsCapability.Parse(answer).ShouldBeNull();

    [Fact]
    public void A_dismissed_concept_and_a_second_name_for_the_same_concept_are_left_out()
    {
        var proposed = new List<KeywordsCapability.Proposed>
        {
            new("Cairo", "Place", "about", null, 0.9),
            new("القاهرة", "Place", "about", null, 0.8),
            new("Giza", "Place", "mentions", null, 0.5)
        };
        var answer = new List<TermMatch>
        {
            new("Cairo", true, [new ConceptMatch(2, "Cairo", "Place", "cairo", 1)]),
            new("القاهرة", true, [new ConceptMatch(2, "Cairo", "Place", "cairo", 1)]),
            new("Giza", true, [new ConceptMatch(5, "Giza", "Place", "giza", 1)])
        };

        var matched = KeywordsCapability.Match(proposed, answer, chosen: [], dismissed: ["5"]);

        matched.Select(m => m.ConceptId).ShouldBe(["2"]);
    }

    [Fact]
    public void The_answer_schema_names_every_field_and_the_limit()
    {
        var schema = KeywordsCapability.Schema(7);
        var concepts = schema["properties"]!["concepts"]!;
        concepts["maxItems"]!.GetValue<int>().ShouldBe(7);
        concepts["items"]!["required"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["name", "type", "fit", "reason", "score"]);
    }

    private static KeywordsCapability Capability(PostForAi post, IKeywordMatcher matcher) =>
        new(new Reader(post), matcher, Options.Create(new AiOptions()));

    internal static CapabilityRun Run(IChatClient chat, ConceptsRequest request) => new(
        new AiJob("j1", "acme", "u1", "keywords", new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:8b", false, null, null), TestClock.Start),
        JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web),
        new CallerCredentials("Bearer t", "acme"), chat, new Output(), new UsageTally());

    private sealed class Reader(PostForAi? post) : IPostReader
    {
        public Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct) => Task.FromResult(post);
    }

    private sealed class Matcher(IReadOnlyList<TermMatch>? answer) : IKeywordMatcher
    {
        public List<ConceptMatchRequest> Asked { get; } = [];
        public List<CallerCredentials> Callers { get; } = [];

        public Task<IReadOnlyList<TermMatch>?> MatchAsync(ConceptMatchRequest request, CallerCredentials caller, CancellationToken ct)
        {
            Asked.Add(request);
            Callers.Add(caller);
            return Task.FromResult(answer);
        }
    }

    private sealed class Output : IJobOutput
    {
        public void Append(string text) { }
    }

    /// <summary>A model that always gives the same answer, and remembers what it was asked.</summary>
    private sealed class ScriptedChat(string answer) : IChatClient
    {
        public List<List<ChatMessage>> Asked { get; } = [];
        public List<ChatOptions?> Options { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Asked.Add([.. messages]);
            Options.Add(options);
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
