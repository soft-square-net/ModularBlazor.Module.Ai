using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Seo;

public sealed class GroupSchemaTests
{
    private static readonly JsonElement ContentSchema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "headline": { "type": "string", "x-group": "main" },
            "metaTitle": { "type": "string", "title": "Meta title", "maxLength": 60, "x-group": "seo", "x-widget": "text" },
            "metaDescription": { "type": "string", "maxLength": 160, "x-group": "seo" },
            "tags": { "type": "array", "items": { "type": "string", "x-lookup": "keywords" } }
          },
          "required": ["headline"]
        }
        """).RootElement;

    /// <summary>The starter post kind's seo group: a description, and Keyword references (concept ids).</summary>
    internal static readonly JsonElement StarterPost = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "headline": { "type": "string", "x-group": "main" },
            "description": { "type": "string", "title": "Summary", "maxLength": 300, "x-group": "seo" },
            "keywords": { "type": "array", "x-group": "seo",
                          "items": { "type": "string", "minLength": 1, "maxLength": 64, "x-reference": "keyword" } },
            "image": { "type": "string", "x-group": "seo", "x-reference": "asset" },
            "section": { "type": "object", "x-group": "seo", "x-lookup": { "key": "taxonomies.terms" } },
            "category": { "type": "array", "x-group": "seo", "items": { "type": "string", "x-reference": "term" } }
          },
          "required": ["headline", "description"]
        }
        """).RootElement;

    [Fact]
    public void Extract_keeps_only_the_groups_values_all_required_and_nothing_else()
    {
        var group = GroupSchema.Extract(ContentSchema, GroupSchema.SeoGroup)!;

        group.Keys.ShouldBe(["metaTitle", "metaDescription"]);
        group.Schema["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["metaTitle", "metaDescription"]);
        group.Schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["metaTitle", "metaDescription"]);
        group.Schema["additionalProperties"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public void Extract_strips_the_platforms_annotations_but_keeps_titles_and_limits()
    {
        var group = GroupSchema.Extract(ContentSchema, GroupSchema.SeoGroup)!;
        var title = group.Schema["properties"]!["metaTitle"]!.AsObject();

        title.ContainsKey("x-group").ShouldBeFalse();
        title.ContainsKey("x-widget").ShouldBeFalse();
        title["title"]!.GetValue<string>().ShouldBe("Meta title");
        title["maxLength"]!.GetValue<int>().ShouldBe(60);
    }

    [Fact]
    public void Keywords_files_categories_and_lookups_are_never_in_the_models_schema()
    {
        var group = GroupSchema.Extract(StarterPost, GroupSchema.SeoGroup)!;

        group.Keys.ShouldBe(["description"]);
        group.KeywordKeys.ShouldBe(["keywords"]);
        group.ChosenKeys.ShouldBe(["keywords", "image", "section", "category"]);
        group.Schema["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["description", GroupSchema.KeywordLabels]);
        group.Schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["description", GroupSchema.KeywordLabels]);
        group.Schema.ToJsonString().ShouldNotContain("x-");
    }

    [Fact]
    public void Keyword_labels_are_short_names_with_a_limit()
    {
        var labels = GroupSchema.Extract(StarterPost, GroupSchema.SeoGroup)!.Schema["properties"]![GroupSchema.KeywordLabels]!;

        labels["type"]!.GetValue<string>().ShouldBe("array");
        labels["maxItems"]!.GetValue<int>().ShouldBe(GroupSchema.MaxKeywordLabels);
        labels["items"]!["type"]!.GetValue<string>().ShouldBe("string");
    }

    [Fact]
    public void A_group_of_references_only_still_asks_for_keyword_labels()
    {
        var schema = JsonDocument.Parse("""
            { "properties": { "keywords": { "type": "array", "x-group": "seo", "items": { "type": "string", "x-reference": "keyword" } } } }
            """).RootElement;

        var group = GroupSchema.Extract(schema, GroupSchema.SeoGroup)!;

        group.Keys.ShouldBeEmpty();
        group.Schema["properties"]!.AsObject().Select(p => p.Key).ShouldBe([GroupSchema.KeywordLabels]);
    }

    [Fact]
    public void A_group_with_nothing_to_write_or_name_gives_nothing()
    {
        var schema = JsonDocument.Parse("""
            { "properties": { "image": { "type": "string", "x-group": "seo", "x-reference": "asset" } } }
            """).RootElement;

        GroupSchema.Extract(schema, GroupSchema.SeoGroup).ShouldBeNull();
    }

    [Fact]
    public void A_field_without_the_group_gives_nothing()
    {
        GroupSchema.Extract(ContentSchema, "social").ShouldBeNull();
        GroupSchema.Extract(JsonDocument.Parse("{}").RootElement, "seo").ShouldBeNull();
    }

    [Fact]
    public void Labels_are_trimmed_unique_and_limited()
    {
        var answer = new JsonObject
        {
            [GroupSchema.KeywordLabels] = new JsonArray("Floods", " floods ", "", "Cairo", 3, new string('x', 200),
                "a", "b", "c", "d", "e", "f", "g")
        };

        GroupSchema.Labels(answer).ShouldBe(["Floods", "Cairo", "a", "b", "c", "d", "e", "f"]);
        GroupSchema.Labels(new JsonObject()).ShouldBeEmpty();
    }

    [Fact]
    public void Merge_changes_only_the_given_keys()
    {
        var content = JsonDocument.Parse("""{ "headline": "H", "metaTitle": "old", "tags": ["a"] }""").RootElement;
        var proposed = new JsonObject { ["metaTitle"] = "new", ["metaDescription"] = "desc", ["headline"] = "hacked" };

        var merged = GroupSchema.Merge(content, proposed, ["metaTitle", "metaDescription"]);

        merged.GetProperty("headline").GetString().ShouldBe("H");
        merged.GetProperty("metaTitle").GetString().ShouldBe("new");
        merged.GetProperty("metaDescription").GetString().ShouldBe("desc");
        merged.GetProperty("tags").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public void Pick_reads_the_current_values()
    {
        var content = JsonDocument.Parse("""{ "headline": "H", "metaTitle": "old" }""").RootElement;
        var picked = GroupSchema.Pick(content, ["metaTitle", "metaDescription"]);
        picked.Select(p => p.Key).ShouldBe(["metaTitle"]);
    }
}

public sealed class SeoAnswerTests
{
    private static readonly string[] Keys = ["metaTitle", "metaDescription"];

    [Fact]
    public void Parse_keeps_the_groups_keys_only()
    {
        var parsed = SeoCapability.Parse("""{ "metaTitle": "T", "metaDescription": "D", "headline": "no" }""", Keys)!;
        parsed.Select(p => p.Key).ShouldBe(["metaTitle", "metaDescription"]);
    }

    [Fact]
    public void Parse_tolerates_code_fences()
    {
        var parsed = SeoCapability.Parse("```json\n{ \"metaTitle\": \"T\" }\n```", Keys)!;
        parsed["metaTitle"]!.GetValue<string>().ShouldBe("T");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("")]
    public void Parse_gives_null_for_anything_but_an_object(string answer)
    {
        SeoCapability.Parse(answer, Keys).ShouldBeNull();
    }

    [Fact]
    public void OnlyAbout_keeps_the_issues_of_the_groups_values()
    {
        FieldIssue[] issues =
        [
            new("/content/metaTitle", "too long"),
            new("/content/metaDescription/0", "nested"),
            new("/content/metaTitleExtra", "a different key"),
            new("/content/headline", "required")
        ];

        SeoCapability.OnlyAbout(issues, Keys).Select(i => i.Message).ShouldBe(["too long", "nested"]);
    }
}

public sealed class SeoCapabilityTests
{
    private static readonly PostForAi Post = new(7, 12, "Floods in Alexandria", "post", 3,
        JsonDocument.Parse("""{ "headline": "Floods", "description": "", "keywords": ["41"] }""").RootElement,
        JsonDocument.Parse("{}").RootElement, ["Heavy rain flooded streets in Alexandria on Monday."]);

    [Fact]
    public async Task The_model_writes_the_description_and_only_names_keywords()
    {
        var fields = new Catalog();
        var run = Run(new ScriptedChat("""{ "description": "Heavy rain flooded Alexandria's streets on Monday.", "keywordLabels": ["Alexandria", "Floods"], "keywords": ["999"] }"""));

        var outcome = await Capability(fields).RunAsync(run, CancellationToken.None);

        outcome.Invalid.ShouldBeFalse();
        outcome.Patches.Count.ShouldBe(2);

        var values = outcome.Patches.Single(p => p.Target == PatchTargets.Values);
        values.BaseVersion.ShouldBe(12);
        values.Values!.Culture.ShouldBe("en");
        values.Values.Set.EnumerateObject().Select(p => p.Name).ShouldBe(["description"]);
        values.Values.Titles.ShouldNotBeNull()["description"].ShouldBe("Summary");

        var keywords = outcome.Patches.Single(p => p.Target == PatchTargets.Keywords).Keywords!;
        keywords.ConceptIds.ShouldBeEmpty();
        keywords.Candidates.Select(c => c.Label).ShouldBe(["Alexandria", "Floods"]);
        keywords.Candidates.ShouldAllBe(c => c.Culture == "en");

        // What DynamicFields checked keeps the post's chosen keywords, never the model's.
        fields.Checked.Single().GetProperty("keywords")[0].GetString().ShouldBe("41");
    }

    [Fact]
    public async Task No_keyword_labels_means_no_keywords_patch()
    {
        var run = Run(new ScriptedChat("""{ "description": "Heavy rain flooded Alexandria's streets on Monday.", "keywordLabels": [] }"""));

        var outcome = await Capability(new Catalog()).RunAsync(run, CancellationToken.None);

        outcome.Patches.Select(p => p.Target).ShouldBe([PatchTargets.Values]);
    }

    [Fact]
    public async Task Keyword_names_carry_the_concepts_Keywords_matched_but_none_is_chosen()
    {
        var matcher = new Matcher([
            new TermMatch("Alexandria", true, [new ConceptMatch(41, "Alexandria", "Place", "alexandria", 1.0)]),
            new TermMatch("Floods", false, [new ConceptMatch(9, "Flood", "Thing", "flood", 0.8)])
        ]);
        var run = Run(new ScriptedChat("""{ "description": "Heavy rain flooded Alexandria's streets on Monday.", "keywordLabels": ["Alexandria", "Floods"] }"""));

        var outcome = await Capability(new Catalog(), matcher).RunAsync(run, CancellationToken.None);

        matcher.Asked.Single().Terms.ShouldBe(["Alexandria", "Floods"]);
        matcher.Asked.Single().Language.ShouldBe("en");
        matcher.Callers.Single().TenantId.ShouldBe("acme");

        var keywords = outcome.Patches.Single(p => p.Target == PatchTargets.Keywords).Keywords!;
        keywords.Matched.ShouldBeTrue();
        keywords.ConceptIds.ShouldBeEmpty();
        keywords.Fields.ShouldNotBeNull().ShouldBe([new KeywordValue("keywords", true)]);
        keywords.Candidates[0].Exact.ShouldBeTrue();
        keywords.Candidates[0].Matches!.Single().Id.ShouldBe(41);
        keywords.Candidates[1].Exact.ShouldBeFalse();
        keywords.Candidates[1].Matches!.Single().Name.ShouldBe("Flood");
    }

    [Fact]
    public async Task Without_Keywords_the_names_stay_hints()
    {
        var run = Run(new ScriptedChat("""{ "description": "Heavy rain flooded Alexandria's streets on Monday.", "keywordLabels": ["Alexandria"] }"""));

        var outcome = await Capability(new Catalog(), new Matcher(null)).RunAsync(run, CancellationToken.None);

        outcome.Invalid.ShouldBeFalse();
        var keywords = outcome.Patches.Single(p => p.Target == PatchTargets.Keywords).Keywords!;
        keywords.Matched.ShouldBeFalse();
        keywords.Candidates.Single().Label.ShouldBe("Alexandria");
        keywords.Candidates.Single().Matches.ShouldBeNull();
    }

    [Fact]
    public async Task The_tenants_approved_pairs_reach_the_prompt_as_examples_and_the_outcome_carries_the_feedback_context()
    {
        var chat = new ScriptedChat("""{ "description": "Heavy rain flooded Alexandria's streets on Monday.", "keywordLabels": [] }""");
        var examples = new Examples([new FeedbackExample("Storm hits Cairo", """{"description":"A storm hit Cairo on Sunday."}""")]);
        var capability = new SeoCapability(new Reader(), new Catalog(), new Matcher(null), Options.Create(new AiOptions()), examples);

        var outcome = await capability.RunAsync(Run(chat), CancellationToken.None);

        examples.Asked.ShouldBe([("seo", "values", "en", "post", true)]);
        var prompt = string.Join(" ", chat.Seen.Select(m => m.Text));
        prompt.ShouldContain("""<example n="1">""");
        prompt.ShouldContain("post: Storm hits Cairo");
        prompt.ShouldContain("""approved: {"description":"A storm hit Cairo on Sunday."}""");
        outcome.Context!.PostKind.ShouldBe("post");
        outcome.Context.Culture.ShouldBe("en");
        outcome.Context.InputHash.Length.ShouldBe(64);
        outcome.Context.InputSummary.Length.ShouldBeLessThanOrEqualTo(600);
    }

    [Fact]
    public async Task Without_examples_the_prompt_has_no_examples_block()
    {
        var chat = new ScriptedChat("""{ "description": "Heavy rain flooded Alexandria's streets on Monday.", "keywordLabels": [] }""");

        await Capability(new Catalog()).RunAsync(Run(chat), CancellationToken.None);

        string.Join(" ", chat.Seen.Select(m => m.Text)).ShouldNotContain("<example");
    }

    private sealed class Examples(IReadOnlyList<FeedbackExample> examples) : IFeedbackExamples
    {
        public List<(string, string, string, string?, bool)> Asked { get; } = [];

        public Task<IReadOnlyList<FeedbackExample>> ForAsync(string capability, string target, string culture, string? postKind, string input, CancellationToken ct)
        {
            Asked.Add((capability, target, culture, postKind, input.Length > 0));
            return Task.FromResult(examples);
        }
    }

    private static SeoCapability Capability(Catalog fields, IKeywordMatcher? keywords = null) =>
        new(new Reader(), fields, keywords ?? new Matcher(null), Options.Create(new AiOptions()));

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

    private static CapabilityRun Run(IChatClient chat) => new(
        new AiJob("j1", "acme", "u1", "seo", new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:8b", false, null, null), TestClock.Start),
        JsonSerializer.SerializeToElement(new SeoRequest(7, "en"), JsonSerializerOptions.Web),
        new CallerCredentials("Bearer t", "acme"), chat, new Output(), new UsageTally());

    private sealed class Reader : IPostReader
    {
        public Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct) => Task.FromResult<PostForAi?>(Post);
    }

    private sealed class Catalog : IFieldCatalog
    {
        public List<JsonElement> Checked { get; } = [];

        public Task<JsonElement?> ContentSchemaAsync(string fieldKey, int version, CallerCredentials caller, CancellationToken ct) =>
            Task.FromResult<JsonElement?>(GroupSchemaTests.StarterPost);

        public Task<IReadOnlyList<FieldIssue>> ValidateAsync(string fieldKey, int version, JsonElement content, JsonElement style,
            CallerCredentials caller, CancellationToken ct)
        {
            Checked.Add(content.Clone());
            return Task.FromResult<IReadOnlyList<FieldIssue>>([]);
        }
    }

    private sealed class Output : IJobOutput
    {
        public void Append(string text) { }
    }

    private sealed class ScriptedChat(string answer) : IChatClient
    {
        public List<ChatMessage> Seen { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Seen.AddRange(messages);
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}

public sealed class KeywordMatchingTests
{
    private static KeywordCandidate C(string label) => new(label, "ar");

    [Fact]
    public void The_request_has_each_name_once_trimmed_and_at_most_twenty()
    {
        var candidates = new[] { C(" القاهرة "), C("القاهرة"), C("Cairo"), C("cairo"), C("  ") }
            .Concat(Enumerable.Range(1, 30).Select(i => C($"t{i}"))).ToList();

        var request = KeywordMatching.Request(candidates, "ar")!;

        request.Language.ShouldBe("ar");
        request.Type.ShouldBeNull();
        request.Terms.Count.ShouldBe(KeywordMatching.MaxTerms);
        request.Terms.Take(3).ShouldBe(["القاهرة", "Cairo", "t1"]);
    }

    [Fact]
    public void No_names_means_no_request()
    {
        KeywordMatching.Request([C(" ")], "ar").ShouldBeNull();
        KeywordMatching.Request([], "ar").ShouldBeNull();
    }

    [Fact]
    public void Matches_go_back_to_their_names_best_first_and_none_is_chosen()
    {
        IReadOnlyList<KeywordValue> fields = [new("keywords", true)];
        var answer = new[]
        {
            new TermMatch("القاهرة", true, [new ConceptMatch(3, "القاهرة الكبرى", "Place", "greater-cairo", 0.7), new ConceptMatch(2, "القاهرة", "Place", "cairo", 1.0)]),
            new TermMatch("فيضانات", false, []),
            new TermMatch("Ghost", true, [])
        };

        var patch = KeywordMatching.Apply([C("القاهرة"), C("فيضانات"), C("Ghost"), C("Unasked")], fields, answer);

        patch.Matched.ShouldBeTrue();
        patch.ConceptIds.ShouldBeEmpty();
        patch.Fields.ShouldBe(fields);
        patch.Candidates[0].Exact.ShouldBeTrue();
        patch.Candidates[0].Matches!.Select(m => m.Id).ShouldBe([2, 3]);
        patch.Candidates[1].Matches!.ShouldBeEmpty();
        patch.Candidates[1].Exact.ShouldBeFalse();
        patch.Candidates[2].Exact.ShouldBeFalse(); // exact with nothing to show is not exact
        patch.Candidates[3].Matches!.ShouldBeEmpty();
        patch.Candidates.Select(c => c.Culture).ShouldAllBe(c => c == "ar");
    }

    [Fact]
    public void At_most_five_matches_per_name()
    {
        var many = Enumerable.Range(1, 8).Select(i => new ConceptMatch(i, $"n{i}", null, null, i / 10.0)).ToList();

        var patch = KeywordMatching.Apply([C("n")], [], [new TermMatch("n", false, many)]);

        patch.Candidates.Single().Matches!.Select(m => m.Id).ShouldBe([8, 7, 6, 5, 4]);
    }

    [Fact]
    public void Keywords_missing_keeps_the_names_as_they_are()
    {
        var candidates = new[] { C("القاهرة") };

        var patch = KeywordMatching.Apply(candidates, [new KeywordValue("keywords", true)], null);

        patch.Matched.ShouldBeFalse();
        patch.Candidates.ShouldBe(candidates);
        patch.ConceptIds.ShouldBeEmpty();
    }

    [Fact]
    public void Fields_say_whether_a_Keyword_value_is_a_list()
    {
        var schema = JsonDocument.Parse("""
            { "properties": {
                "keywords": { "type": "array", "items": { "type": "string", "x-reference": "keyword" } },
                "mainTopic": { "type": "string", "x-reference": "keyword" } } }
            """).RootElement;

        KeywordMatching.Fields(schema, ["keywords", "mainTopic"])
            .ShouldBe([new KeywordValue("keywords", true), new KeywordValue("mainTopic", false)]);
    }
}
