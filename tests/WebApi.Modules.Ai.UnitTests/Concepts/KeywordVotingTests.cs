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

/// <summary>A3: the similar posts' votes rank and confirm the model's keyword names; they never create or tick anything.</summary>
public sealed class KeywordVotingTests
{
    private static readonly CallerCredentials Caller = new("Bearer t", "acme");

    private static ConceptVote Vote(int id, string name, double share, int posts) =>
        new(id, share, posts, new ConceptMatch(id, name, "Thing", name.ToLowerInvariant(), 1));

    private static RelatedVotes Votes(params ConceptVote[] votes) => new(5, votes);

    // ---- the arithmetic

    [Fact]
    public void Nearer_posts_weigh_more_and_the_share_is_over_all_the_similar_posts()
    {
        var votes = KeywordVoting.Tally([[1, 2], [1], [3], [1, 3]]);

        votes.Select(v => v.ConceptId).ShouldBe([1, 3, 2]);
        votes[0].Posts.ShouldBe(3);
        votes[1].Posts.ShouldBe(2);
        var total = KeywordVoting.RankWeight(0) + KeywordVoting.RankWeight(1) + KeywordVoting.RankWeight(2) + KeywordVoting.RankWeight(3);
        votes[0].Share.ShouldBe((KeywordVoting.RankWeight(0) + KeywordVoting.RankWeight(1) + KeywordVoting.RankWeight(3)) / total, 0.001);
        votes.ShouldAllBe(v => v.Share > 0 && v.Share <= 1);
        KeywordVoting.Tally([]).ShouldBeEmpty();
    }

    [Fact]
    public void A_concept_listed_twice_by_one_post_counts_once()
    {
        var votes = KeywordVoting.Tally([[7, 7, 7], [8]]);
        votes.Single(v => v.ConceptId == 7).Posts.ShouldBe(1);
    }

    [Fact]
    public void Concept_ids_are_read_from_the_keyword_values_as_strings_or_numbers_and_lists()
    {
        var content = JsonDocument.Parse("""{ "keywords": ["3", 5, "x", "-2", "3"], "about": "9", "title": "10", "empty": null }""").RootElement;

        KeywordVoting.ConceptIds(content, ["keywords", "about", "empty", "missing"]).ShouldBe([3, 5, 9]);
        KeywordVoting.ConceptIds(JsonDocument.Parse("[1]").RootElement, ["keywords"]).ShouldBeEmpty();
    }

    [Fact]
    public void Keyword_values_are_found_in_every_group_but_lookups_and_other_references_are_not()
    {
        var schema = JsonDocument.Parse("""
            { "properties": {
                "keywords": { "type": "array", "x-group": "seo", "items": { "x-reference": "keyword" } },
                "about": { "type": "string", "x-group": "main", "x-reference": "keyword" },
                "cover": { "type": "string", "x-reference": "asset" },
                "section": { "type": "string", "x-reference": "keyword", "x-lookup": { "source": "terms" } },
                "headline": { "type": "string" } } }
            """).RootElement;

        GroupSchema.KeywordKeysOf(schema).ShouldBe(["keywords", "about"]);
        GroupSchema.KeywordKeysOf(JsonDocument.Parse("{}").RootElement).ShouldBeEmpty();
    }

    [Fact]
    public void Only_a_concept_most_of_the_similar_posts_carry_is_offered_by_the_votes_alone()
    {
        KeywordVoting.PostsToOffer(5).ShouldBe(4);
        KeywordVoting.PostsToOffer(2).ShouldBe(2);
        KeywordVoting.Offerable(Vote(1, "A", 0.9, 4), postsRead: 5).ShouldBeTrue();
        KeywordVoting.Offerable(Vote(1, "A", 0.6, 3), postsRead: 5).ShouldBeFalse(); // three of five is not most
        KeywordVoting.Offerable(Vote(1, "A", 0.9, 1), postsRead: 1).ShouldBeFalse(); // one post is an anecdote
    }

    [Fact]
    public void A_like_concept_is_confirmed_by_two_similar_posts_with_a_fair_share()
    {
        KeywordVoting.Confirms(Vote(1, "A", 0.5, 2)).ShouldBeTrue();
        KeywordVoting.Confirms(Vote(1, "A", 0.9, 1)).ShouldBeFalse();
        KeywordVoting.Confirms(Vote(1, "A", 0.2, 2)).ShouldBeFalse();
    }

    [Fact]
    public void Folding_reads_case_diacritics_arabic_letter_forms_and_the_article_as_one()
    {
        KeywordVoting.Fold("  New  Cairo ").ShouldBe(KeywordVoting.Fold("new cairo"));
        KeywordVoting.Fold("Café").ShouldBe(KeywordVoting.Fold("Cafe"));
        KeywordVoting.Fold("الإسكندرية").ShouldBe(KeywordVoting.Fold("اسكندريه"));
        KeywordVoting.Fold("القاهرة").ShouldBe(KeywordVoting.Fold("قاهرة"));
        KeywordVoting.Fold("Cairo").ShouldNotBe(KeywordVoting.Fold("Giza"));
    }

    // ---- ranking and confirming

    private static KeywordsCapability.Proposed P(string name, double score, string fit = "keywords") => new(name, "Thing", fit, null, score);

    private static TermMatch Exact(string term, int id, string name) => new(term, true, [new ConceptMatch(id, name, "Thing", name.ToLowerInvariant(), 1)]);

    [Fact]
    public void What_the_similar_posts_carry_ranks_higher_than_what_the_model_alone_proposed()
    {
        var proposed = new[] { P("Floods", 0.7), P("Rain", 0.7) };
        var answer = new[] { Exact("Floods", 1, "Floods"), Exact("Rain", 2, "Rain") };

        var matched = KeywordsCapability.Match(proposed, answer, [], [], Votes(Vote(2, "Rain", 0.9, 4), Vote(9, "Other", 0.5, 2)));

        matched.Select(m => m.ConceptId).First().ShouldBe("2");
        matched[0].Basis.ShouldBe(SuggestionBases.NameAndVotes);
        matched[0].Votes.ShouldBe(4);
        matched.Single(m => m.ConceptId == "1").Basis.ShouldBe(SuggestionBases.Name);
        matched.Single(m => m.ConceptId == "1").Score.ShouldBeLessThan(matched[0].Score);
    }

    [Fact]
    public void Without_votes_the_model_s_scores_are_untouched()
    {
        var proposed = new[] { P("Floods", 0.7) };
        var answer = new[] { Exact("Floods", 1, "Floods") };

        KeywordsCapability.Match(proposed, answer, [], [], null).Single().Score.ShouldBe(0.7);
        KeywordsCapability.Match(proposed, answer, [], [], RelatedVotes.None).Single().Score.ShouldBe(0.7);
        // Keywords not asked: the votes cannot be applied to anything either.
        KeywordsCapability.Match(proposed, null, [], [], Votes(Vote(1, "Floods", 1, 5))).Single().ConceptId.ShouldBeNull();
    }

    [Fact]
    public void A_new_name_whose_like_concept_the_similar_posts_confirm_becomes_that_existing_concept()
    {
        var proposed = new[] { P("Central Bank of Egypt", 0.8, "about") };
        var answer = new[] { new TermMatch("Central Bank of Egypt", false, [new ConceptMatch(30, "Central Bank", "Organization", "central-bank", 0.7)]) };

        var matched = KeywordsCapability.Match(proposed, answer, [], [], Votes(Vote(30, "Central Bank", 0.8, 3)));

        var suggestion = matched.Single();
        suggestion.ConceptId.ShouldBe("30");
        suggestion.Name.ShouldBe("Central Bank");
        suggestion.Basis.ShouldBe(SuggestionBases.NameAndVotes);
        suggestion.Fit.ShouldBe("about");
        suggestion.Score.ShouldBeLessThanOrEqualTo(0.7); // a like concept is never as strong as the very name
    }

    [Fact]
    public void A_like_concept_the_votes_do_not_confirm_stays_a_new_name_with_the_voted_ones_first()
    {
        var proposed = new[] { P("Central Bank of Egypt", 0.8) };
        var answer = new[]
        {
            new TermMatch("Central Bank of Egypt", false,
            [
                new ConceptMatch(30, "Central Bank", "Organization", "central-bank", 0.8),
                new ConceptMatch(31, "Bank of England", "Organization", "boe", 0.5)
            ])
        };

        // One similar post carries 31: not enough to stand for the name, enough to lead the like list.
        var matched = KeywordsCapability.Match(proposed, answer, [], [], Votes(Vote(31, "Bank of England", 0.2, 1)));

        var suggestion = matched.Single();
        suggestion.ConceptId.ShouldBeNull();
        suggestion.Basis.ShouldBe(SuggestionBases.New);
        suggestion.Similar!.Select(s => s.Id).ShouldBe([31, 30]);
    }

    [Fact]
    public void A_like_concept_with_a_weak_keywords_score_is_not_confirmed_even_when_carried()
    {
        var proposed = new[] { P("Cairo University", 0.8) };
        var answer = new[] { new TermMatch("Cairo University", false, [new ConceptMatch(2, "Cairo", "Place", "cairo", 0.5)]) };

        var matched = KeywordsCapability.Match(proposed, answer, [], [], Votes(Vote(2, "Cairo", 0.9, 4)));

        // The name stays new; the votes still offer the concept the similar posts agree on, as a separate suggestion.
        matched.Select(m => (m.Name, m.ConceptId, m.Basis)).ShouldBe([("Cairo University", null, SuggestionBases.New), ("Cairo", "2", SuggestionBases.Votes)]);
    }

    [Fact]
    public void A_concept_the_similar_posts_agree_on_is_offered_after_the_model_s_picks()
    {
        var proposed = new[] { P("Floods", 0.4) };
        var answer = new[] { Exact("Floods", 1, "Floods") };

        var matched = KeywordsCapability.Match(proposed, answer, [], [], Votes(Vote(1, "Floods", 0.5, 2), Vote(7, "Alexandria", 0.9, 4)), take: 3);

        matched.Select(m => m.ConceptId).ShouldBe(["1", "7"]);
        var offered = matched[1];
        offered.Basis.ShouldBe(SuggestionBases.Votes);
        offered.Votes.ShouldBe(4);
        offered.Name.ShouldBe("Alexandria");
        offered.Score.ShouldBeLessThanOrEqualTo(KeywordVoting.MaxVotedOnlyScore);
        offered.Reason.ShouldBeNull(); // the model did not say it: no words are made up for it
    }

    [Fact]
    public void Offers_by_the_votes_alone_are_few_and_never_what_the_post_has_or_the_editor_dismissed()
    {
        var votes = Votes(Vote(11, "A", 0.9, 4), Vote(12, "B", 0.8, 4), Vote(13, "C", 0.7, 4), Vote(14, "D", 0.6, 4));

        // take 10 allows two: a fifth of the room.
        KeywordsCapability.Match([], [], [], [], votes, take: 10).Select(m => m.ConceptId).ShouldBe(["11", "12"]);
        // The post carries 11, the editor dismissed 12: the next ones come in.
        KeywordsCapability.Match([], [], chosen: ["11"], dismissed: ["12"], votes, take: 10).Select(m => m.ConceptId).ShouldBe(["13", "14"]);
    }

    [Fact]
    public void A_concept_is_suggested_once_whichever_way_it_was_found()
    {
        var proposed = new[] { P("Floods", 0.8), P("سيول", 0.7), P("Flood waters", 0.6) };
        var answer = new[]
        {
            Exact("Floods", 1, "Floods"),
            Exact("سيول", 1, "Floods"),
            new TermMatch("Flood waters", false, [new ConceptMatch(1, "Floods", "Thing", "floods", 0.7)])
        };

        var matched = KeywordsCapability.Match(proposed, answer, [], [], Votes(Vote(1, "Floods", 0.9, 4)), take: 9);

        matched.Count(m => m.ConceptId == "1").ShouldBe(1);
        matched.Count.ShouldBe(1);
    }

    [Fact]
    public void Two_new_names_that_read_alike_are_one()
    {
        var proposed = new[] { P("New Cairo", 0.8), P("new  cairo", 0.7), P("القاهرة الجديدة", 0.6), P("قاهرة جديدة", 0.5) };

        KeywordsCapability.Match(proposed, [], [], [], null).Select(m => m.Name).ShouldBe(["New Cairo", "القاهرة الجديدة"]);
    }

    [Fact]
    public void A_new_name_that_reads_like_a_suggested_concept_is_left_out()
    {
        var proposed = new[] { P("Alexandria", 0.9), P("alexandria", 0.5) };
        var answer = new[] { Exact("Alexandria", 41, "Alexandria") };

        // "alexandria" differs only in case: Keywords answers it from the same term entry (ignoring case) and it is the same concept.
        KeywordsCapability.Match(proposed, answer, [], [], null).Count.ShouldBe(1);
    }

    // ---- the reader of similar posts

    [Fact]
    public async Task The_votes_are_the_concepts_of_the_published_posts_the_caller_may_read()
    {
        var similar = new Similar([2, 3, 4]);
        var posts = new Posts(new Dictionary<int, JsonElement?>
        {
            [2] = JsonDocument.Parse("""{ "keywords": ["10", "11"] }""").RootElement,
            [3] = JsonDocument.Parse("""{ "keywords": ["10"] }""").RootElement,
            [4] = null // the caller may not read it: not counted
        });
        var fields = new Fields(JsonDocument.Parse("""{ "properties": { "keywords": { "type": "array", "items": { "x-reference": "keyword" } } } }""").RootElement);
        var names = new Names([new ConceptMatch(10, "Floods", "Thing", "floods", 1), new ConceptMatch(11, "Rain", "Thing", "rain", 1)]);

        var votes = await ReaderOf(similar, posts, fields, names).VotesAsync(Source(1), "en", Caller, CancellationToken.None);

        votes.PostsRead.ShouldBe(2);
        votes.Votes.Select(v => (v.ConceptId, v.Posts)).ShouldBe([(10, 2), (11, 1)]);
        votes.Votes[0].Concept!.Name.ShouldBe("Floods");
        similar.Asked.Single().Except.ShouldBe(1);
        similar.Asked.Single().Text.ShouldContain("Heavy rain");
        similar.Callers.Single().Authorization.ShouldBe("Bearer t");
        fields.Asked.ShouldBe(1); // one schema for posts of one kind
        names.Language.ShouldBe("en");
        names.Ids.ShouldBe([10, 11]);
    }

    [Fact]
    public async Task A_concept_keywords_does_not_return_is_not_voted_for()
    {
        var posts = new Posts(new Dictionary<int, JsonElement?> { [2] = JsonDocument.Parse("""{ "keywords": ["10", "99"] }""").RootElement });
        var fields = new Fields(JsonDocument.Parse("""{ "properties": { "keywords": { "items": { "x-reference": "keyword" } } } }""").RootElement);
        var names = new Names([new ConceptMatch(10, "Floods", "Thing", "floods", 1)]); // 99 is retired

        var votes = await ReaderOf(new Similar([2]), posts, fields, names).VotesAsync(Source(1), "en", Caller, CancellationToken.None);

        votes.Votes.Select(v => v.ConceptId).ShouldBe([10]);
    }

    [Fact]
    public async Task Without_keywords_the_posts_still_count_but_nothing_can_be_voted_for()
    {
        var posts = new Posts(new Dictionary<int, JsonElement?> { [2] = JsonDocument.Parse("""{ "keywords": ["10"] }""").RootElement });
        var fields = new Fields(JsonDocument.Parse("""{ "properties": { "keywords": { "items": { "x-reference": "keyword" } } } }""").RootElement);

        var votes = await ReaderOf(new Similar([2]), posts, fields, new Names(null)).VotesAsync(Source(1), "en", Caller, CancellationToken.None);

        votes.PostsRead.ShouldBe(1);
        votes.Votes.ShouldBeEmpty();
    }

    [Fact]
    public async Task No_search_or_an_unreachable_content_is_no_votes_and_no_failure()
    {
        var none = await ReaderOf(new Similar([]), new Posts([]), new Fields(null), new Names(null)).VotesAsync(Source(1), "en", Caller, CancellationToken.None);
        none.ShouldBe(RelatedVotes.None);

        var down = await ReaderOf(new Similar([2]), new Posts(null), new Fields(null), new Names(null)).VotesAsync(Source(1), "en", Caller, CancellationToken.None);
        down.ShouldBe(RelatedVotes.None);
    }

    [Fact]
    public async Task The_votes_can_be_turned_off_by_setting_zero_posts()
    {
        var similar = new Similar([2]);
        var reader = new RelatedConceptsReader(similar, new Posts([]), new Fields(null), new Names(null),
            Options.Create(new AiOptions { KeywordVotePosts = 0 }));

        (await reader.VotesAsync(Source(1), "en", Caller, CancellationToken.None)).ShouldBe(RelatedVotes.None);
        similar.Asked.ShouldBeEmpty();
    }

    // ---- the capability

    [Fact]
    public async Task The_job_asks_search_as_the_caller_and_the_votes_shape_the_patch()
    {
        var post = Source(7);
        var chat = new Scripted("""
            { "concepts": [
                { "name": "Floods", "type": "Thing", "fit": "keywords", "reason": "subject", "score": 0.5 },
                { "name": "Rain", "type": "Thing", "fit": "keywords", "reason": "cause", "score": 0.5 } ] }
            """);
        var matcher = new FakeMatcher([Exact("Floods", 1, "Floods"), Exact("Rain", 2, "Rain")]);
        var related = new FakeRelated(Votes(Vote(2, "Rain", 1, 5), Vote(5, "Alexandria", 0.9, 4)));
        var capability = new KeywordsCapability(new Reader(post), matcher, Options.Create(new AiOptions()), related);

        var outcome = await capability.RunAsync(RunOf(chat, new ConceptsRequest(7, "en", [], [], 6)), CancellationToken.None);

        var concepts = outcome.Patches.Single().Concepts!;
        concepts.RelatedPosts.ShouldBe(5);
        concepts.Suggestions.Select(s => s.ConceptId).ShouldBe(["2", "1", "5"]);
        concepts.Suggestions.Select(s => s.Basis).ShouldBe([SuggestionBases.NameAndVotes, SuggestionBases.Name, SuggestionBases.Votes]);
        related.Callers.Single().Authorization.ShouldBe("Bearer t");
        related.Callers.Single().TenantId.ShouldBe("acme");
        outcome.Patches.Single().Rationale!.ShouldContain("5 most similar");
    }

    [Fact]
    public async Task A_request_can_leave_the_votes_out_and_the_answer_is_the_models_alone()
    {
        var chat = new Scripted("""{ "concepts": [ { "name": "Floods", "type": "Thing", "fit": "keywords", "reason": "s", "score": 0.5 } ] }""");
        var related = new FakeRelated(Votes(Vote(5, "Alexandria", 0.9, 4)));
        var capability = new KeywordsCapability(new Reader(Source(7)), new FakeMatcher([Exact("Floods", 1, "Floods")]), Options.Create(new AiOptions()), related);

        var outcome = await capability.RunAsync(RunOf(chat, new ConceptsRequest(7, "en", [], [], 6, Related: false)), CancellationToken.None);

        related.Callers.ShouldBeEmpty();
        outcome.Patches.Single().Concepts!.Suggestions.Select(s => s.ConceptId).ShouldBe(["1"]);
        outcome.Patches.Single().Concepts!.RelatedPosts.ShouldBe(0);
    }

    [Fact]
    public async Task A_search_that_fails_never_fails_the_job()
    {
        var chat = new Scripted("""{ "concepts": [ { "name": "Floods", "type": "Thing", "fit": "keywords", "reason": "s", "score": 0.5 } ] }""");
        var capability = new KeywordsCapability(new Reader(Source(7)), new FakeMatcher([Exact("Floods", 1, "Floods")]), Options.Create(new AiOptions()),
            new FakeRelated(RelatedVotes.None));

        var outcome = await capability.RunAsync(RunOf(chat, new ConceptsRequest(7, "en", [], [], 6)), CancellationToken.None);

        outcome.Patches.Single().Concepts!.Suggestions.Single().Score.ShouldBe(0.5);
    }

    [Fact]
    public void The_suggester_says_in_the_readers_language_how_many_similar_posts_carry_a_concept()
    {
        var result = new AiJobResult([new SuggestionPatch("p", PatchTargets.Concepts, 7, 1,
            Concepts: new ConceptsPatch("en",
            [
                new ConceptSuggestion("Rain", "2", "Thing", "keywords", 0.9, "cause", Votes: 4, Basis: SuggestionBases.NameAndVotes),
                new ConceptSuggestion("Floods", "1", "Thing", "keywords", 0.5, null)
            ], true, RelatedPosts: 5))], [], "x", null);

        var english = AiKeywordSuggester.ToSuggestions(result, 10);
        english[0].Reasons.ShouldBe(["Suggested by AI", "cause", "On 4 of the 5 most similar published posts"]);
        english[1].Reasons.ShouldBe(["Suggested by AI"]);

        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ar");
            AiKeywordSuggester.ToSuggestions(result, 10)[0].Reasons.Last().ShouldContain("4");
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = previous; }
    }

    // ---- fakes

    private static PostForAi Source(int id) => new(id, 2, "Floods in Alexandria", "post", 1, JsonDocument.Parse("{}").RootElement,
        JsonDocument.Parse("{}").RootElement, ["Heavy rain flooded the streets of Alexandria on Monday."]);

    private static RelatedConceptsReader ReaderOf(ISimilarPosts similar, IPostReader posts, IFieldCatalog fields, IConceptLookup names) =>
        new(similar, posts, fields, names, Options.Create(new AiOptions()));

    private static CapabilityRun RunOf(IChatClient chat, ConceptsRequest request) => new(
        new AiJob("j1", "acme", "u1", "keywords", new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:8b", false, null, null), TestClock.Start),
        JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web), Caller, chat, new Output(), new UsageTally());

    private sealed class Similar(IReadOnlyList<int> ids) : ISimilarPosts
    {
        public List<(string Text, int Except)> Asked { get; } = [];
        public List<CallerCredentials> Callers { get; } = [];

        public Task<IReadOnlyList<int>> PostsAsync(string text, int exceptPostId, int take, CallerCredentials caller, CancellationToken ct)
        {
            Asked.Add((text, exceptPostId));
            Callers.Add(caller);
            return Task.FromResult(ids);
        }
    }

    /// <summary>Posts by id: a value is the post's root content, null a post the caller may not read; a null map is Content being down.</summary>
    private sealed class Posts(Dictionary<int, JsonElement?>? byId) : IPostReader
    {
        public Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct)
        {
            if (byId is null) throw new ModuleUnavailableException("Content could not be reached.");
            if (!byId.TryGetValue(postId, out var content) || content is null) return Task.FromResult<PostForAi?>(null);
            return Task.FromResult<PostForAi?>(new PostForAi(postId, 1, "t", "post", 1, content.Value, JsonDocument.Parse("{}").RootElement, []));
        }
    }

    private sealed class Fields(JsonElement? schema) : IFieldCatalog
    {
        public int Asked { get; private set; }

        public Task<JsonElement?> ContentSchemaAsync(string fieldKey, int version, CallerCredentials caller, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(schema);
        }

        public Task<IReadOnlyList<FieldIssue>> ValidateAsync(string fieldKey, int version, JsonElement content, JsonElement style, CallerCredentials caller, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FieldIssue>>([]);
    }

    private sealed class Names(IReadOnlyList<ConceptMatch>? answer) : IConceptLookup
    {
        public IReadOnlyList<int>? Ids { get; private set; }
        public string? Language { get; private set; }

        public Task<IReadOnlyList<ConceptMatch>?> LookupAsync(IReadOnlyList<int> ids, string language, CallerCredentials caller, CancellationToken ct)
        {
            Ids = ids;
            Language = language;
            return Task.FromResult(answer);
        }
    }

    private sealed class Reader(PostForAi post) : IPostReader
    {
        public Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct) => Task.FromResult<PostForAi?>(post);
    }

    private sealed class FakeMatcher(IReadOnlyList<TermMatch> answer) : IKeywordMatcher
    {
        public Task<IReadOnlyList<TermMatch>?> MatchAsync(ConceptMatchRequest request, CallerCredentials caller, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TermMatch>?>(answer);
    }

    private sealed class FakeRelated(RelatedVotes votes) : IRelatedConcepts
    {
        public List<CallerCredentials> Callers { get; } = [];

        public Task<RelatedVotes> VotesAsync(PostForAi post, string culture, CallerCredentials caller, CancellationToken ct)
        {
            Callers.Add(caller);
            return Task.FromResult(votes);
        }
    }

    private sealed class Output : IJobOutput
    {
        public void Append(string text) { }
    }

    private sealed class Scripted(string answer) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
