using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ardalis.Specification;
using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.FormatAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using static soft.square.net.WebApi.Modules.Ai.UnitTests.Formats.FormatTestData;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Formats;

/// <summary>The <c>format</c> capability with a scripted model and fake DynamicFields / Content: nothing is called for real.</summary>
public sealed class FormatCapabilityTests
{
    private readonly IKindReader _kinds = Substitute.For<IKindReader>();
    private readonly IDisplayCatalog _displays = Substitute.For<IDisplayCatalog>();
    private readonly IPostFeatureReader _features = Substitute.For<IPostFeatureReader>();
    private readonly IFormatExamples _examples = Substitute.For<IFormatExamples>();
    private readonly IRepository<FormatProposal> _proposals = Substitute.For<IRepository<FormatProposal>>();
    private readonly List<FormatProposal> _kept = [];
    private IDisplayChecker Checker { get; set; } = LocalDisplayChecker.Instance;

    public FormatCapabilityTests()
    {
        _kinds.GetAsync("post.news", null, Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>()).Returns(News);
        _displays.ListAsync("post.news", Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>())
            .Returns([new DisplaySummary("full", new Dictionary<string, string>(), 1, false, TestClock.Start, 1),
                      new DisplaySummary("full-photo-first", new Dictionary<string, string>(), 1, false, TestClock.Start, 1),
                      new DisplaySummary("card", new Dictionary<string, string>(), 1, false, TestClock.Start, 1)]);
        _examples.FindAsync(Arg.Any<FormatContext>(), Arg.Any<int>(), Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>())
            .Returns([new FormatExample("full", new Dictionary<string, string> { ["en"] = "Standard" }, Trees(ValidTree()), ExampleSources.Published)]);
        _proposals.AddAsync(Arg.Any<FormatProposal>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _kept.Add(call.Arg<FormatProposal>());
            return call.Arg<FormatProposal>();
        });
    }

    private FormatCapability Capability() => new(_kinds, _displays, _features, _examples, Checker, _proposals, new TestClock());

    [Fact]
    public async Task A_valid_answer_becomes_a_display_suggestion_and_a_kept_proposal_but_nothing_is_saved()
    {
        var chat = new ScriptedChat(Answer(ValidTree()));

        var outcome = await Capability().RunAsync(Run(chat, new FormatRequest("post.news", null, null, "ar", null)), CancellationToken.None);

        outcome.Invalid.ShouldBeFalse();
        var patch = outcome.Patches.Single();
        patch.Target.ShouldBe(PatchTargets.Display);
        var display = patch.Display!;
        display.FieldKey.ShouldBe("post.news");
        display.FieldVersion.ShouldBe(3);
        display.Key.ShouldBe("full-photo-first-2"); // full-photo-first is taken
        display.Title["ar"].ShouldBe("الصورة أولاً");
        display.Title["en"].ShouldBe("Photo first");
        display.Reasons.ShouldBe(["الصورة تجذب القارئ", "العنوان تحتها"]);
        display.Valid.ShouldBeTrue();
        display.Examples.ShouldBe(["full"]);
        display.Trees.GetProperty("default").GetProperty("kind").GetString().ShouldBe("stack");

        var kept = _kept.Single();
        kept.PatchId.ShouldBe(patch.Id);
        kept.UserId.ShouldBe("u1");
        kept.Disposition.ShouldBe(FormatDispositions.Proposed);
        kept.Valid.ShouldBeTrue();
        kept.Repairs.ShouldBe(0);
        kept.ProposedNodes.ShouldBe(DisplayTreeCheck.Count(ValidTree()));

        await _displays.DidNotReceiveWithAnyArgs().SaveDraftAsync(default!, default!, default, default!, default!, default!, default);
    }

    [Fact]
    public async Task The_editors_name_gives_the_key_and_the_title_in_the_request_language()
    {
        var chat = new ScriptedChat(Answer(ValidTree()));

        var outcome = await Capability().RunAsync(Run(chat, new FormatRequest("post.news", "Big Picture", null, "en", "mobile")), CancellationToken.None);

        var display = outcome.Patches.Single().Display!;
        display.Key.ShouldBe("full-big-picture");
        display.Title["en"].ShouldBe("Big Picture");
        display.Title["ar"].ShouldBe("الصورة أولاً");
        display.Device.ShouldBe("mobile");
    }

    [Fact]
    public async Task An_invalid_answer_goes_back_once_with_the_issues()
    {
        var bad = ValidTree();
        ((JsonArray)bad["children"]!).RemoveAt(3); // no lead image: the safe fixes never add a role
        var chat = new ScriptedChat(Answer(bad), Answer(ValidTree()));

        var outcome = await Capability().RunAsync(Run(chat, new FormatRequest("post.news", null, null, "ar", null)), CancellationToken.None);

        outcome.Invalid.ShouldBeFalse();
        chat.Asked.Count.ShouldBe(2);
        chat.Asked[1].Last().Text.ShouldContain("lead image");
        _kept.Single().Repairs.ShouldBe(1);
    }

    [Fact]
    public async Task Roles_still_missing_after_the_repair_are_added_and_said()
    {
        var bare = JsonNode.Parse("""{ "id": "page", "kind": "stack", "children": [ { "id": "body", "kind": "children" } ] }""")!.AsObject();
        var chat = new ScriptedChat(Answer(bare), Answer(bare));

        var created = await FormatCapability.CreateAsync(Run(chat, new FormatRequest("post.news", null, null, "ar", null)),
            new FormatContext(News, null, "ar", null), [], ["full"], null, CancellationToken.None);

        created.PassedBeforeRoles.ShouldBeFalse();
        created.Repairs.ShouldBe(1);
        created.Fixes.ShouldContain(f => f.Contains("title"));
        DisplayTreeCheck.Check(News, "full-x", Trees(created.Tree!)).Where(i => !i.Warning).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_answer_that_is_never_a_tree_is_invalid_and_kept_nowhere()
    {
        var chat = new ScriptedChat("not json", "still not json");

        var outcome = await Capability().RunAsync(Run(chat, new FormatRequest("post.news", null, null, "ar", null)), CancellationToken.None);

        outcome.Invalid.ShouldBeTrue();
        outcome.Patches.ShouldBeEmpty();
        _kept.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_model_is_asked_with_the_answer_schema_and_the_examples()
    {
        var chat = new ScriptedChat(Answer(ValidTree()));

        await Capability().RunAsync(Run(chat, new FormatRequest("post.news", null, null, "ar", null)), CancellationToken.None);

        chat.Options.Single()!.ResponseFormat.ShouldBeOfType<ChatResponseFormatJson>().Schema.ShouldNotBeNull();
        var prompt = string.Join("\n", chat.Asked.Single().Select(m => m.Text));
        prompt.ShouldContain("post.news");
        prompt.ShouldContain("full-photo-first"); // a key it may not use
        prompt.ShouldContain("\"headline\"");
    }

    [Fact]
    public async Task A_post_gives_its_features_and_an_unknown_kind_or_post_fails_the_job()
    {
        _features.GetAsync(7, "ar", Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>())
            .Returns(new PostFeatures("post.news", "12", 1500, 6, 0, 0, 1, 2, 4, "ar"));
        var chat = new ScriptedChat(Answer(ValidTree()));

        var outcome = await Capability().RunAsync(Run(chat, new FormatRequest("post.news", null, 7, "ar", null)), CancellationToken.None);

        outcome.Patches.Single().PostId.ShouldBe(7);
        var features = JsonDocument.Parse(_kept.Single().Features).RootElement;
        features.GetProperty("length").GetString().ShouldBe("long");
        features.GetProperty("images").GetInt32().ShouldBe(6);

        await Should.ThrowAsync<CapabilityException>(() =>
            Capability().RunAsync(Run(new ScriptedChat("{}"), new FormatRequest("post.nope", null, null, "ar", null)), CancellationToken.None));
        await Should.ThrowAsync<CapabilityException>(() =>
            Capability().RunAsync(Run(new ScriptedChat("{}"), new FormatRequest("post.news", null, 99, "ar", null)), CancellationToken.None));
    }

    [Fact]
    public async Task The_checker_decides_and_its_issues_go_back_to_the_model()
    {
        // DynamicFields' dry run refuses the first tree (something the local rules do not know), then passes.
        var checker = Substitute.For<IDisplayChecker>();
        var calls = 0;
        checker.CheckAsync(default!, default!, default!, default!, default!, default).ReturnsForAnyArgs(_ =>
            Task.FromResult<IReadOnlyList<TreeIssue>>(++calls == 1 ? [new TreeIssue("/trees/default/children/0", "DF says no")] : []));
        Checker = checker;
        var chat = new ScriptedChat(Answer(ValidTree()));

        var outcome = await Capability().RunAsync(Run(chat, new FormatRequest("post.news", null, null, "ar", null)), CancellationToken.None);

        outcome.Invalid.ShouldBeFalse();
        chat.Asked.Count.ShouldBe(2);
        chat.Asked[1].Last().Text.ShouldContain("DF says no");
        await checker.Received().CheckAsync(News, "full-new", Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<JsonObject>(),
            Arg.Is<CallerCredentials>(c => c.Authorization == "Bearer t"), Arg.Any<CancellationToken>());
        await checker.Received().CheckAsync(News, "full-photo-first-2", Arg.Is<IReadOnlyDictionary<string, string>>(t => t["ar"] == "الصورة أولاً"),
            Arg.Any<JsonObject>(), Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_page_without_the_body_goes_back_and_gets_it_at_the_end_as_a_last_resort()
    {
        var noBody = ValidTree();
        ((JsonArray)noBody["children"]!).RemoveAt(4);
        var chat = new ScriptedChat(Answer(noBody));

        var created = await FormatCapability.CreateAsync(Run(chat, new FormatRequest("post.news", null, null, "en", null)),
            new FormatContext(News, null, "en", null), [], ["full"], null, CancellationToken.None);

        chat.Asked.Count.ShouldBe(2);
        chat.Asked[1].Last().Text.ShouldContain("body");
        created.Fixes.ShouldContain("added the post's body at the end");
        DisplayTreeCheck.ShowsBody(created.Tree!).ShouldBeTrue();
    }

    [Theory]
    [InlineData("", "ar", null, null, null, "PostKind")]
    [InlineData("post.news", "arabic", null, null, null, "Culture")]
    [InlineData("post.news", "ar", "amp", null, null, "Device")]
    [InlineData("post.news", "ar", null, "a name far too long for a format, longer than sixty characters in all", null, "Name")]
    [InlineData("post.news", "ar", null, null, 0, "PostId")]
    public async Task A_bad_request_is_refused_before_a_job_starts(string kind, string culture, string? device, string? name, int? postId, string field)
    {
        var result = await new StartFormatHandler(null!).Handle(
            new StartFormatCommand(new FormatRequest(kind, name, postId, culture, device), new CallerCredentials("Bearer t", "acme")), CancellationToken.None);

        result.Status.ShouldBe(ResultStatus.Invalid);
        result.ValidationErrors.Single().Identifier.ShouldBe(field);
    }

    [Fact]
    public void The_title_falls_back_to_the_name_in_words()
    {
        var title = FormatCapability.Title(new Dictionary<string, string>(), "photo-first", "full-photo-first");
        title["en"].ShouldBe("photo first");
        title["ar"].ShouldBe("photo first");

        FormatCapability.Title(new Dictionary<string, string>(), null, "full-ai", "صورة كبيرة", "ar")["ar"].ShouldBe("صورة كبيرة");
    }

    internal static CapabilityRun Run(IChatClient chat, FormatRequest request) => new(
        new AiJob("j1", "acme", "u1", Capabilities.Format, new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:4b", false, null, null), TestClock.Start),
        JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web),
        new CallerCredentials("Bearer t", "acme"), chat, new Output(), new UsageTally());

    private sealed class Output : IJobOutput
    {
        public void Append(string text) { }
    }

    /// <summary>Answers in turn; the last answer repeats.</summary>
    internal sealed class ScriptedChat(params string[] answers) : IChatClient
    {
        public List<List<ChatMessage>> Asked { get; } = [];
        public List<ChatOptions?> Options { get; } = [];

        private string Next(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            Asked.Add([.. messages]);
            Options.Add(options);
            return answers[Math.Min(Asked.Count - 1, answers.Length - 1)];
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Next(messages, options))));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var answer = Next(messages, options);
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
