using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Media;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Media;

/// <summary>The <c>media</c> capability, with a scripted model, a fake Media and a fake Keywords: no model or server is called.</summary>
public sealed class MediaCapabilityTests
{
    private static readonly Guid FileId = Guid.Parse("6f1c2a52-4b0e-4a8e-9a43-1f8f3b2c9d10");

    private static readonly MediaForAi Tower = new(FileId, "cairo-tower.jpg", "image/jpeg", "Image", 3, true,
        [new MediaTextForAi("ar", "برج القاهرة عند الغروب", null, null, null)],
        [new MediaKeywordForAi(4, "القاهرة", "Cairo")],
        ["Photos", "Cairo 2026"]);

    private const string Answer = """
        { "ar": { "description": "برج القاهرة عند الغروب", "altText": "برج القاهرة عند الغروب", "caption": "" },
          "en": { "description": "The Cairo Tower at sunset", "altText": "The Cairo Tower at sunset", "caption": "" },
          "keywords": [ "برج القاهرة", "القاهرة" ] }
        """;

    [Fact]
    public async Task Proposes_only_the_empty_fields_translated_or_drafted_and_matches_the_names()
    {
        var chat = new ScriptedChat(Answer);
        var matcher = new Matcher([
            new TermMatch("برج القاهرة", true, [new ConceptMatch(12, "برج القاهرة", "Place", "cairo-tower", 1.0)]),
            new TermMatch("القاهرة", true, [new ConceptMatch(4, "القاهرة", "Place", "cairo", 1.0)])
        ]);

        var outcome = await Capability(Tower, matcher).RunAsync(Run(chat, new MediaRequest(FileId, "ar")), CancellationToken.None);

        outcome.Invalid.ShouldBeFalse();
        var media = outcome.Patches.Single(p => p.Target == PatchTargets.Media);
        media.BaseVersion.ShouldBe(3);
        media.PostId.ShouldBe(0);
        media.Media!.FileId.ShouldBe(FileId);
        // The Arabic description is the editor's: never proposed again. The empty captions stay empty.
        media.Media.Fields.Select(f => (f.Language, f.Field, f.Basis)).ShouldBe([
            ("ar", "altText", MediaFieldProposal.Draft),
            ("en", "description", MediaFieldProposal.Translation),
            ("en", "altText", MediaFieldProposal.Draft)
        ]);
        media.Media.Fields[1].Value.ShouldBe("The Cairo Tower at sunset");

        // The file already has Cairo (concept 4): only the tower is proposed.
        var keywords = outcome.Patches.Single(p => p.Target == PatchTargets.Keywords).Keywords!;
        keywords.Matched.ShouldBeTrue();
        keywords.Candidates.Single().Label.ShouldBe("برج القاهرة");
        keywords.Candidates.Single().Exact.ShouldBeTrue();
        matcher.Asked.Single().Language.ShouldBe("ar");
        matcher.Callers.Single().Authorization.ShouldBe("Bearer t");
    }

    [Fact]
    public async Task The_model_gets_the_file_its_folders_and_the_posts_title_as_data()
    {
        var chat = new ScriptedChat(Answer);
        var post = new PostForAi(9, 1, "Cairo lights up for the new year", "post", 1,
            JsonDocument.Parse("{}").RootElement, JsonDocument.Parse("{}").RootElement, []);

        await new MediaCapability(new Reader(Tower), new Posts(post), new Matcher(null), Options.Create(new AiOptions()))
            .RunAsync(Run(chat, new MediaRequest(FileId, "en", PostId: 9)), CancellationToken.None);

        var messages = chat.Asked.Single();
        messages[0].Text.ShouldContain("Never guess what is in a picture");
        messages[0].Text.ShouldContain("in English, as that language's encyclopedia");
        var user = messages[1].Text;
        user.ShouldContain("Name: cairo-tower.jpg");
        user.ShouldContain("Folders: Photos / Cairo 2026");
        user.ShouldContain("Post: Cairo lights up for the new year");
        user.ShouldContain("Keywords it has: القاهرة / Cairo");
        user.ShouldContain("description: برج القاهرة عند الغروب");
        chat.Options.Single()!.ResponseFormat.ShouldBeOfType<ChatResponseFormatJson>();
    }

    [Fact]
    public async Task Without_Keywords_the_names_are_hints()
    {
        var outcome = await Capability(Tower, new Matcher(null)).RunAsync(Run(new ScriptedChat(Answer), new MediaRequest(FileId, "ar")), CancellationToken.None);

        var keywords = outcome.Patches.Single(p => p.Target == PatchTargets.Keywords).Keywords!;
        keywords.Matched.ShouldBeFalse();
        // A name the file already has (by its name) is left out even unmatched.
        keywords.Candidates.Select(c => c.Label).ShouldBe(["برج القاهرة"]);
    }

    [Fact]
    public async Task A_file_with_every_text_written_and_nothing_new_has_nothing_to_suggest()
    {
        var full = Tower with
        {
            Texts =
            [
                new MediaTextForAi("ar", "وصف", "بديل", "تعليق", null),
                new MediaTextForAi("en", "description", "alt", "caption", null)
            ]
        };
        var chat = new ScriptedChat("""
            { "ar": { "description": "x", "altText": "y", "caption": "z" }, "en": { "description": "x", "altText": "y", "caption": "z" }, "keywords": [] }
            """);

        var outcome = await Capability(full, new Matcher(null)).RunAsync(Run(chat, new MediaRequest(FileId, "ar")), CancellationToken.None);

        outcome.Patches.ShouldBeEmpty();
        outcome.Issues.Single().Code.ShouldBe(MediaCapability.Written);
    }

    [Fact]
    public async Task A_model_that_proposes_nothing_is_not_reported_as_texts_written()
    {
        var empty = Tower with { Texts = [], Keywords = [] };
        var chat = new ScriptedChat("""
            { "ar": { "description": "", "altText": "", "caption": "" }, "en": { "description": "", "altText": "", "caption": "" }, "keywords": [] }
            """);

        var outcome = await Capability(empty, new Matcher(null)).RunAsync(Run(chat, new MediaRequest(FileId, "ar")), CancellationToken.None);

        outcome.Patches.ShouldBeEmpty();
        outcome.Issues.Single().Code.ShouldBe(MediaCapability.Nothing);
        chat.Asked.Count.ShouldBe(1); // nothing to translate: no second call
    }

    [Fact]
    public async Task English_echoed_into_Arabic_is_dropped_and_translated_in_a_second_call()
    {
        // Browser test P22: English saved, Arabic empty; a small model repeated the English and proposed no keywords.
        var english = Tower with
        {
            Texts = [new MediaTextForAi("en", "The Cairo Tower at sunset", "The Cairo Tower", "Cairo at dusk", null)],
            Keywords = []
        };
        var chat = new ScriptedChat(
            """
            { "ar": { "description": "The Cairo Tower at sunset", "altText": "", "caption": "Cairo at dusk" },
              "en": { "description": "The Cairo Tower at sunset", "altText": "The Cairo Tower", "caption": "Cairo at dusk" }, "keywords": [] }
            """,
            """{ "translations": [ "برج القاهرة عند الغروب", "برج القاهرة", "القاهرة عند الغسق" ] }""");

        var outcome = await Capability(english, new Matcher(null)).RunAsync(Run(chat, new MediaRequest(FileId, "ar")), CancellationToken.None);

        chat.Asked.Count.ShouldBe(2);
        var second = chat.Asked[1];
        second[1].Text.ShouldContain("1. (description, into \"ar\") The Cairo Tower at sunset");
        second[1].Text.ShouldContain("3. (caption, into \"ar\") Cairo at dusk");
        var fields = outcome.Patches.Single(p => p.Target == PatchTargets.Media).Media!.Fields;
        fields.Select(f => (f.Language, f.Field, f.Value, f.Basis)).ShouldBe([
            ("ar", "description", "برج القاهرة عند الغروب", MediaFieldProposal.Translation),
            ("ar", "altText", "برج القاهرة", MediaFieldProposal.Translation),
            ("ar", "caption", "القاهرة عند الغسق", MediaFieldProposal.Translation)
        ]);
    }

    [Fact]
    public async Task The_texts_typed_in_the_form_stand_for_the_saved_ones()
    {
        // Saved: Arabic description only. Typed (not saved): English description; Arabic cleared.
        var chat = new ScriptedChat(
            """{ "ar": { "description": "", "altText": "", "caption": "" }, "en": { "description": "Typed", "altText": "", "caption": "" }, "keywords": [] }""",
            """{ "translations": [ "نص مكتوب" ] }""");
        var typed = new MediaRequest(FileId, "ar", Texts: [new MediaTextForAi("en", "Typed text", null, null, null)]);

        var outcome = await Capability(Tower, new Matcher(null)).RunAsync(Run(chat, typed), CancellationToken.None);

        chat.Asked[0][1].Text.ShouldContain("description: Typed text");
        chat.Asked[0][1].Text.ShouldNotContain("برج القاهرة عند الغروب");
        var field = outcome.Patches.Single(p => p.Target == PatchTargets.Media).Media!.Fields.ShouldHaveSingleItem();
        (field.Language, field.Field, field.Value).ShouldBe(("ar", "description", "نص مكتوب"));
    }

    [Theory]
    [InlineData("برج القاهرة", "ar", null, true)]
    [InlineData("The tower", "ar", null, false)]
    [InlineData("The tower", "en", null, true)]
    [InlineData("برج القاهرة", "en", null, false)]
    [InlineData("The tower", "en", "the tower", false)] // a copy of the source
    [InlineData("", "en", null, false)]
    public void A_proposal_must_be_in_its_language_and_not_a_copy(string value, string language, string? source, bool fits) =>
        MediaCapability.Fits(value, language, source).ShouldBe(fits);

    [Fact]
    public async Task An_answer_that_is_not_the_texts_is_asked_once_more_then_reported_invalid()
    {
        var chat = new ScriptedChat("It is a tower.");

        var outcome = await Capability(Tower, new Matcher(null)).RunAsync(Run(chat, new MediaRequest(FileId, "ar")), CancellationToken.None);

        chat.Asked.Count.ShouldBe(2);
        chat.Asked[1].Last().Text.ShouldContain("not one JSON object");
        outcome.Invalid.ShouldBeTrue();
        outcome.Patches.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_file_the_caller_cannot_see_or_describe_fails_the_job()
    {
        await Should.ThrowAsync<CapabilityException>(() =>
            Capability(null, new Matcher(null)).RunAsync(Run(new ScriptedChat(Answer), new MediaRequest(FileId, "ar")), CancellationToken.None));
        var ex = await Should.ThrowAsync<CapabilityException>(() =>
            Capability(Tower with { CanEdit = false }, new Matcher(null)).RunAsync(Run(new ScriptedChat(Answer), new MediaRequest(FileId, "ar")), CancellationToken.None));
        ex.Message.ShouldContain("may not describe");
    }

    [Fact]
    public void Parse_cleans_and_cuts_the_texts_to_Medias_lengths()
    {
        var answer = MediaCapability.Parse($$"""
            ```json
            { "ar": { "description": "  <b>نص</b> ", "altText": "{{new string('a', 300)}}", "caption": 5 },
              "en": { "description": "text" },
              "keywords": [ " Cairo ", "cairo", "", "Nile" ] }
            ```
            """);

        answer.ShouldNotBeNull();
        answer.Text("ar", "description").ShouldBe("نص");
        answer.Text("ar", "altText").Length.ShouldBe(250);
        answer.Text("ar", "caption").ShouldBe("");
        answer.Text("en", "caption").ShouldBe("");
        answer.Keywords.ShouldBe(["Cairo", "Nile"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{ "ar": { "description": "x" } }""")]
    [InlineData("""{ "ar": "x", "en": {} }""")]
    public void Parse_refuses_what_is_not_both_languages(string answer) => MediaCapability.Parse(answer).ShouldBeNull();

    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("ar-EG", "ar")]
    [InlineData("fr", "ar")]
    public void The_keyword_language_is_arabic_unless_english(string culture, string expected) =>
        MediaCapability.Culture(culture).ShouldBe(expected);

    private static MediaCapability Capability(MediaForAi? file, IKeywordMatcher matcher) =>
        new(new Reader(file), new Posts(null), matcher, Options.Create(new AiOptions()));

    private static CapabilityRun Run(IChatClient chat, MediaRequest request) => new(
        new AiJob("j1", "acme", "u1", "media", new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:8b", false, null, null), TestClock.Start),
        JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web),
        new CallerCredentials("Bearer t", "acme"), chat, new Output(), new UsageTally());

    private sealed class Reader(MediaForAi? file) : IMediaReader
    {
        public Task<MediaForAi?> GetAsync(Guid fileId, CallerCredentials caller, CancellationToken ct) => Task.FromResult(file);
    }

    private sealed class Posts(PostForAi? post) : IPostReader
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

    /// <summary>A model that gives the answers in turn (the last one again after that), and remembers what it was asked.</summary>
    private sealed class ScriptedChat(params string[] answers) : IChatClient
    {
        private string Next => answers[Math.Min(Asked.Count - 1, answers.Length - 1)];

        public List<List<ChatMessage>> Asked { get; } = [];
        public List<ChatOptions?> Options { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answers[0])));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Asked.Add([.. messages]);
            Options.Add(options);
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, Next);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
