using System.Globalization;
using Ardalis.Specification;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Keywords;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Concepts;

/// <summary>
/// "Suggest with AI" as Module.Seo asks it: the real router and job starter, over a job queue that a test finishes
/// itself (no runner, no model).
/// </summary>
public sealed class AiKeywordSuggesterTests
{
    private readonly IReadRepository<AiSettings> _settings = Substitute.For<IReadRepository<AiSettings>>();
    private readonly IAccessScopes _access = Substitute.For<IAccessScopes>();
    private readonly ITenantContext _tenant = Substitute.For<ITenantContext>();
    private readonly AiOptions _options = new() { Ollama = { Endpoint = "http://ollama:11434", ChatModel = "qwen3:8b" } };
    private readonly Store _store = new();
    private readonly Queue _queue = new();
    private readonly AiKeywordRuns _runs;
    private CallerCredentials? _caller = new("Bearer t", "acme");

    public AiKeywordSuggesterTests()
    {
        _access.UserId.Returns("u1");
        _access.HasPermissionAsync(AiPermissions.Use, Arg.Any<CancellationToken>()).Returns(true);
        _tenant.TenantId.Returns("acme");
        _runs = new AiKeywordRuns(_store);
    }

    private static KeywordSuggestionRequest Ask(string postId = "7", string culture = "en", bool onRequest = true) =>
        new(postId, 12, culture) { OnRequest = onRequest, Chosen = ["3"], Dismissed = ["4"], Take = 10 };

    [Fact]
    public void It_is_the_ai_source_and_runs_on_request_only()
    {
        var suggester = Suggester();
        suggester.Key.ShouldBe("ai");
        suggester.OnRequestOnly.ShouldBeTrue();
    }

    [Fact]
    public async Task Without_the_editors_request_it_asks_nothing()
    {
        (await Suggester().SuggestAsync(Ask(onRequest: false), CancellationToken.None)).ShouldBeEmpty();
        _queue.Work.ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_ai_use_the_caller_is_refused()
    {
        _access.HasPermissionAsync(AiPermissions.Use, Arg.Any<CancellationToken>()).Returns(false);

        await Should.ThrowAsync<UnauthorizedAccessException>(() => Suggester().SuggestAsync(Ask(), CancellationToken.None));
        _queue.Work.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_tenant_with_keyword_suggestions_off_gets_nothing_and_no_model_is_called()
    {
        var settings = AiSettings.Default();
        settings.Update("admin", true, null, [new PolicyChange(Capabilities.Keywords, RoutingMode.Off, null, null)], TestClock.Start);
        _settings.FirstOrDefaultAsync(Arg.Any<ISpecification<AiSettings>>(), Arg.Any<CancellationToken>()).Returns(settings);

        (await Suggester().SuggestAsync(Ask(), CancellationToken.None)).ShouldBeEmpty();
        _queue.Work.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_post_id_that_is_not_Contents_gets_nothing()
    {
        (await Suggester().SuggestAsync(Ask(postId: "abc"), CancellationToken.None)).ShouldBeEmpty();
        _queue.Work.ShouldBeEmpty();
    }

    [Fact]
    public async Task It_runs_a_keywords_job_as_the_caller_and_answers_its_concepts()
    {
        _queue.OnEnqueue = work => work.Job.Complete(Result(
            new ConceptSuggestion("Alexandria", "41", "Place", "about", 1.0, "named in the headline"),
            new ConceptSuggestion("Egyptian Meteorological Authority", null, "Organization", "mentions", 0.5, null)), TestClock.Start);

        var suggestions = await WithUiCulture("en", () => Suggester().SuggestAsync(Ask(), CancellationToken.None));

        var work = _queue.Work.Single();
        work.Job.Capability.ShouldBe(Capabilities.Keywords);
        work.Job.UserId.ShouldBe("u1");
        work.Job.Route.ServedBy.ShouldBe("ollama:qwen3:8b");
        work.Caller.ShouldBe(new CallerCredentials("Bearer t", "acme"));
        work.Request.GetProperty("postId").GetInt32().ShouldBe(7);
        work.Request.GetProperty("culture").GetString().ShouldBe("en");
        work.Request.GetProperty("chosen")[0].GetString().ShouldBe("3");
        work.Request.GetProperty("dismissed")[0].GetString().ShouldBe("4");

        suggestions.Count.ShouldBe(2);
        suggestions[0].ConceptId.ShouldBe("41");
        suggestions[0].Score.ShouldBe(AiKeywordSuggester.MaxScore);
        suggestions[0].Fits.ShouldBe([KeywordFits.About]);
        suggestions[0].Reasons.ShouldBe(["Suggested by AI", "named in the headline"]);
        suggestions[1].IsNew.ShouldBeTrue();
        suggestions[1].Name.ShouldBe("Egyptian Meteorological Authority");
        suggestions[1].Type.ShouldBe("Organization");
        suggestions[1].Score.ShouldBe(0.4);
        suggestions[1].Reasons.ShouldBe(["Suggested by AI"]);
        suggestions.ShouldAllBe(s => s.IsValid());
        _runs.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Arabic_names_come_with_reasons_in_the_readers_language()
    {
        _queue.OnEnqueue = work => work.Job.Complete(Result(
            new ConceptSuggestion("الإسكندرية", "41", "Place", "about", 0.9, "في العنوان"),
            new ConceptSuggestion("الهيئة العامة للأرصاد الجوية", null, "Organization", "mentions", 0.5, "مصدر الخبر")), TestClock.Start);

        var suggestions = await WithUiCulture("ar-EG", () => Suggester().SuggestAsync(Ask(culture: "ar"), CancellationToken.None));

        _queue.Work.Single().Request.GetProperty("culture").GetString().ShouldBe("ar");
        suggestions.Select(s => s.Name).ShouldBe(["الإسكندرية", "الهيئة العامة للأرصاد الجوية"]);
        suggestions[0].Reasons.ShouldBe(["اقترحه الذكاء الاصطناعي", "في العنوان"]);
        suggestions[1].ConceptId.ShouldBeNull();
        suggestions[1].Reasons.ShouldBe(["اقترحه الذكاء الاصطناعي", "مصدر الخبر"]);
    }

    [Fact]
    public async Task When_the_host_stops_waiting_the_job_goes_on_and_the_next_ask_gets_its_answer()
    {
        using (var hostLimit = new CancellationTokenSource())
        {
            var first = Suggester().SuggestAsync(Ask(), hostLimit.Token);
            await hostLimit.CancelAsync();
            await Should.ThrowAsync<OperationCanceledException>(() => first);
        }

        var job = _queue.Work.Single().Job;
        job.Status.ShouldBe(JobStatuses.Queued);
        job.Cancellation.IsCancellationRequested.ShouldBeFalse();

        job.Complete(Result(new ConceptSuggestion("Alexandria", "41", "Place", "about", 1.0, null)), TestClock.Start);
        var second = await Suggester().SuggestAsync(Ask(), CancellationToken.None);

        _queue.Work.Count.ShouldBe(1); // one model call for both asks
        second.Single().ConceptId.ShouldBe("41");

        // Delivered: asking again is a new question for the model.
        _queue.OnEnqueue = work => work.Job.Complete(Result(), TestClock.Start);
        await Suggester().SuggestAsync(Ask(), CancellationToken.None);
        _queue.Work.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Another_user_or_language_does_not_share_a_running_job()
    {
        using var stop = new CancellationTokenSource();
        var english = Suggester().SuggestAsync(Ask(), stop.Token);
        var arabic = Suggester().SuggestAsync(Ask(culture: "ar"), stop.Token);
        _access.UserId.Returns("u2");
        var otherUser = Suggester().SuggestAsync(Ask(), stop.Token);

        _queue.Work.Count.ShouldBe(3);
        await stop.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => Task.WhenAll(english, arabic, otherUser));
    }

    [Fact]
    public async Task A_failed_job_is_an_error_and_is_not_kept()
    {
        _queue.OnEnqueue = work => work.Job.Fail("Post 7 was not found, or you may not see it.", TestClock.Start);

        var error = await Should.ThrowAsync<InvalidOperationException>(() => Suggester().SuggestAsync(Ask(), CancellationToken.None));

        error.Message.ShouldContain("Post 7");
        _runs.Count.ShouldBe(0);
    }

    [Fact]
    public async Task No_model_configured_is_an_error_without_a_job()
    {
        _options.Ollama.Endpoint = "";

        var error = await Should.ThrowAsync<InvalidOperationException>(() => Suggester().SuggestAsync(Ask(), CancellationToken.None));

        error.Message.ShouldContain("No local model");
        _queue.Work.ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_a_caller_to_read_the_post_as_it_refuses()
    {
        _caller = null;
        await Should.ThrowAsync<UnauthorizedAccessException>(() => Suggester().SuggestAsync(Ask(), CancellationToken.None));
    }

    [Fact]
    public void Suggestions_keep_the_hosts_rules()
    {
        var result = Result(
            new ConceptSuggestion("A", null, null, "elsewhere", 2.0, null),
            new ConceptSuggestion("B", null, null, "keywords", 0.1, null),
            new ConceptSuggestion("C", null, null, "keywords", 0.1, null));

        var suggestions = AiKeywordSuggester.ToSuggestions(result, take: 2);

        suggestions.Count.ShouldBe(2);
        suggestions[0].Score.ShouldBe(AiKeywordSuggester.MaxScore);
        suggestions[0].Fits.ShouldBe([KeywordFits.Keywords]);
        suggestions.ShouldAllBe(s => s.IsValid());
        AiKeywordSuggester.ToSuggestions(new AiJobResult([], [], "x", null), 10).ShouldBeEmpty();
    }

    // Availability (GET /keywords/availability): the button shows only when the suggester can serve.

    [Fact]
    public async Task Available_when_the_caller_has_ai_use_and_a_model_serves_keywords() =>
        (await Availability()).ShouldBe(new KeywordAvailability(true));

    [Fact]
    public async Task Not_available_without_ai_use()
    {
        _access.HasPermissionAsync(AiPermissions.Use, Arg.Any<CancellationToken>()).Returns(false);
        (await Availability()).ShouldBe(new KeywordAvailability(false, KeywordAvailability.NotAllowed));
    }

    [Fact]
    public async Task Not_available_when_the_tenant_turned_it_off()
    {
        var settings = AiSettings.Default();
        settings.Update("admin", true, null, [new PolicyChange(Capabilities.Keywords, RoutingMode.Off, null, null)], TestClock.Start);
        _settings.FirstOrDefaultAsync(Arg.Any<ISpecification<AiSettings>>(), Arg.Any<CancellationToken>()).Returns(settings);
        (await Availability()).ShouldBe(new KeywordAvailability(false, KeywordAvailability.Off));
    }

    [Fact]
    public async Task Not_available_without_a_model()
    {
        _options.Ollama.Endpoint = "";
        (await Availability()).ShouldBe(new KeywordAvailability(false, KeywordAvailability.NoModel));
    }

    private async Task<KeywordAvailability> Availability()
    {
        var result = await new GetKeywordAvailabilityHandler(Router(), _access).Handle(new GetKeywordAvailabilityQuery(), CancellationToken.None);
        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    private AiKeywordSuggester Suggester() =>
        new(new JobStarter(Router(), _store, _queue, _access, _tenant, new TestClock()), _runs, _access, _tenant, new FixedCaller(() => _caller));

    private AiRouter Router()
    {
        var clients = Substitute.For<IChatClientFactory>();
        clients.Supports(Arg.Any<string>()).Returns(true);
        return new AiRouter(_settings, Substitute.For<IReadRepository<AiProvider>>(), Substitute.For<IReadRepository<AiUsageRecord>>(),
            clients, Options.Create(_options), new TestClock());
    }

    private static AiJobResult Result(params ConceptSuggestion[] suggestions) => new(
        [new SuggestionPatch("p1", PatchTargets.Concepts, 7, 12, Concepts: new ConceptsPatch("en", suggestions, Matched: true))],
        [], "ollama:qwen3:8b", null);

    private static async Task<T> WithUiCulture<T>(string culture, Func<Task<T>> run)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try { return await run(); }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private sealed class FixedCaller(Func<CallerCredentials?> caller) : ICurrentCaller
    {
        public CallerCredentials? Get() => caller();
    }

    private sealed class Store : IAiJobStore
    {
        private readonly Dictionary<string, AiJob> _jobs = [];

        public void Add(AiJob job) => _jobs[job.Id] = job;

        public AiJob? Find(string id) => _jobs.GetValueOrDefault(id);
    }

    /// <summary>The queue the runner reads; here a test decides how each job ends (or leaves it running).</summary>
    private sealed class Queue : IAiJobQueue
    {
        public List<AiJobWork> Work { get; } = [];
        public Action<AiJobWork>? OnEnqueue { get; set; }

        public bool TryEnqueue(AiJobWork work)
        {
            Work.Add(work);
            // After the starter has stored the job, as the runner would.
            if (OnEnqueue is { } finish) _ = Task.Run(async () => { await Task.Delay(10); finish(work); });
            return true;
        }
    }
}
