using System.Text.Json;
using System.Text.Json.Nodes;
using Ardalis.Specification;
using soft.square.net.WebApi.Modules.Ai.Core.FormatAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;
using static soft.square.net.WebApi.Modules.Ai.UnitTests.Formats.FormatTestData;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Formats;

/// <summary>Apply (a display draft, as the editor), Reject, the training export and the proposal's rules.</summary>
public sealed class FormatApplyTests
{
    private static readonly CallerCredentials Caller = new("Bearer t", "acme");
    private readonly IRepository<FormatProposal> _proposals = Substitute.For<IRepository<FormatProposal>>();
    private readonly IKindReader _kinds = Substitute.For<IKindReader>();
    private readonly IDisplayCatalog _displays = Substitute.For<IDisplayCatalog>();
    private readonly IAccessScopes _access = Substitute.For<IAccessScopes>();
    private readonly List<FormatProposal> _stored = [];
    private readonly List<JsonObject> _sent = [];

    public FormatApplyTests()
    {
        _access.UserId.Returns("u1");
        _kinds.GetAsync("post.news", null, Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>()).Returns(News);
        _proposals.FirstOrDefaultAsync(Arg.Any<ISpecification<FormatProposal>>(), Arg.Any<CancellationToken>())
            .Returns(call => _stored.FirstOrDefault(p => call.Arg<ISpecification<FormatProposal>>().IsSatisfiedBy(p)));
        _displays.SaveDraftAsync("post.news", Arg.Any<string>(), 0, Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<JsonObject>(),
                Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _sent.Add(call.Arg<JsonObject>());
                return new DisplaySaveResult(true, false, [], 1);
            });
    }

    private FormatProposal Proposal(string patchId = "p1", string user = "u1", JsonObject? tree = null)
    {
        var trees = Trees(tree ?? ValidTree());
        var proposal = FormatProposal.Create(patchId, "j1", user, "post.news", 3, "full-photo-first", """{"en":"Photo first","ar":"الصورة أولاً"}""",
            "ar", null, null, "{}", ["full"], "ollama qwen3:4b", true, 0, trees.ToJsonString(), DisplayTreeCheck.CountAll(trees), TestClock.Start);
        _stored.Add(proposal);
        return proposal;
    }

    private IDisplayChecker _checker = LocalDisplayChecker.Instance;

    private ApplyFormatHandler Apply() => new(_proposals, _kinds, _displays, _checker, _access, new TestClock());

    [Fact]
    public async Task Applying_as_proposed_saves_a_draft_as_the_editor_and_records_accepted()
    {
        var proposal = Proposal();

        var result = await Apply().Handle(new ApplyFormatCommand(new FormatApplyRequest("p1"), Caller), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new FormatApplied("post.news", "full-photo-first", 1, FormatDispositions.Accepted, 0));
        await _displays.Received(1).SaveDraftAsync("post.news", "full-photo-first", 0,
            Arg.Is<IReadOnlyDictionary<string, string>>(t => t["ar"] == "الصورة أولاً"), Arg.Any<JsonObject>(), Caller, Arg.Any<CancellationToken>());
        proposal.Disposition.ShouldBe(FormatDispositions.Accepted);
        proposal.SavedTrees.ShouldNotBeNull();
        await _proposals.Received(1).UpdateAsync(proposal, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Applying_an_edited_tree_records_edited_with_the_nodes_changed()
    {
        var proposal = Proposal();
        var edited = ValidTree();
        ((JsonArray)edited["children"]!).Add(JsonNode.Parse("""{ "id": "rule", "kind": "divider" }"""));

        var result = await Apply().Handle(new ApplyFormatCommand(
            new FormatApplyRequest("p1", JsonSerializer.SerializeToElement(Trees(edited))), Caller), CancellationToken.None);

        result.Value.Disposition.ShouldBe(FormatDispositions.Edited);
        result.Value.ChangedNodes.ShouldBe(1);
        proposal.ChangedNodes.ShouldBe(1);
    }

    [Fact]
    public async Task An_invalid_tree_is_never_sent()
    {
        var proposal = Proposal();
        var edited = ValidTree();
        ((JsonArray)edited["children"]!).RemoveAt(1); // the title

        var result = await Apply().Handle(new ApplyFormatCommand(
            new FormatApplyRequest("p1", JsonSerializer.SerializeToElement(Trees(edited))), Caller), CancellationToken.None);

        result.Status.ShouldBe(ResultStatus.Invalid);
        result.ValidationErrors.ShouldContain(e => e.ErrorMessage.Contains("title"));
        _sent.ShouldBeEmpty();
        proposal.Disposition.ShouldBe(FormatDispositions.Proposed);
    }

    [Fact]
    public async Task A_tree_the_checker_refuses_is_never_sent()
    {
        Proposal();
        _checker = Substitute.For<IDisplayChecker>();
        _checker.CheckAsync(default!, default!, default!, default!, default!, default)
            .ReturnsForAnyArgs(Task.FromResult<IReadOnlyList<TreeIssue>>([new TreeIssue("/trees/default", "byline missing"), new TreeIssue("/x", "just a warning", true)]));

        var result = await Apply().Handle(new ApplyFormatCommand(new FormatApplyRequest("p1"), Caller), CancellationToken.None);

        result.Status.ShouldBe(ResultStatus.Invalid);
        result.ValidationErrors.Single().Identifier.ShouldBe("/trees/default");
        _sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task DynamicFields_refusal_comes_back_as_issues_and_nothing_is_recorded()
    {
        var proposal = Proposal();
        _displays.SaveDraftAsync(default!, default!, default, default!, default!, default!, default)
            .ReturnsForAnyArgs(new DisplaySaveResult(false, false, [new FieldIssue("/trees/default/kind", "nope")], 0));

        var result = await Apply().Handle(new ApplyFormatCommand(new FormatApplyRequest("p1"), Caller), CancellationToken.None);

        result.Status.ShouldBe(ResultStatus.Invalid);
        result.ValidationErrors.Single().Identifier.ShouldBe("/trees/default/kind");
        proposal.Disposition.ShouldBe(FormatDispositions.Proposed);
    }

    [Fact]
    public async Task An_existing_display_is_never_overwritten()
    {
        Proposal();
        _displays.SaveDraftAsync(default!, default!, default, default!, default!, default!, default)
            .ReturnsForAnyArgs(new DisplaySaveResult(false, true, [], 0));

        (await Apply().Handle(new ApplyFormatCommand(new FormatApplyRequest("p1"), Caller), CancellationToken.None)).Status.ShouldBe(ResultStatus.Conflict);
    }

    [Fact]
    public async Task Only_the_editor_who_asked_can_apply_and_only_once()
    {
        Proposal("p2", user: "u2");
        (await Apply().Handle(new ApplyFormatCommand(new FormatApplyRequest("p2"), Caller), CancellationToken.None)).Status.ShouldBe(ResultStatus.NotFound);

        Proposal();
        (await Apply().Handle(new ApplyFormatCommand(new FormatApplyRequest("p1"), Caller), CancellationToken.None)).IsSuccess.ShouldBeTrue();
        (await Apply().Handle(new ApplyFormatCommand(new FormatApplyRequest("p1"), Caller), CancellationToken.None)).Status.ShouldBe(ResultStatus.Conflict);
        _sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Rejecting_records_rejected_and_an_applied_format_cannot_be_rejected()
    {
        var reject = new RejectFormatHandler(_proposals, _access, new TestClock());
        var proposal = Proposal();
        (await reject.Handle(new RejectFormatCommand("p1"), CancellationToken.None)).IsSuccess.ShouldBeTrue();
        proposal.Disposition.ShouldBe(FormatDispositions.Rejected);
        proposal.DecidedAt.ShouldBe(TestClock.Start);

        // A rejected format may still be applied later (the editor changed their mind).
        (await Apply().Handle(new ApplyFormatCommand(new FormatApplyRequest("p1"), Caller), CancellationToken.None)).IsSuccess.ShouldBeTrue();
        (await reject.Handle(new RejectFormatCommand("p1"), CancellationToken.None)).Status.ShouldBe(ResultStatus.Conflict);
    }

    [Fact]
    public void A_training_row_has_no_user_and_no_text()
    {
        var proposal = Proposal();
        proposal.Apply(Trees(ValidTree()).ToJsonString(), 0, TestClock.Start);

        var row = FormatProposalRow.From(proposal);

        row.Examples.ShouldBe(["full"]);
        row.Disposition.ShouldBe(FormatDispositions.Accepted);
        row.SavedTrees.ShouldNotBeNull();
        typeof(FormatProposalRow).GetProperties().Select(p => p.Name).ShouldNotContain("UserId");
        typeof(FormatProposalRow).GetProperties().Select(p => p.Name).ShouldNotContain("Title");
    }

    [Fact]
    public void A_proposal_needs_its_ids_and_keeps_its_strings_short()
    {
        Should.Throw<DomainException>(() => FormatProposal.Create("", "j", "u", "post.news", 1, "full-x", "{}", "ar", null, null, "{}", [], "s", true, 0, "{}", 1, TestClock.Start));
        Should.Throw<DomainException>(() => FormatProposal.Create("p", "j", "", "post.news", 1, "full-x", "{}", "ar", null, null, "{}", [], "s", true, 0, "{}", 1, TestClock.Start));
        var p = FormatProposal.Create("p", "j", "u", "post.news", 1, "full-x", "{}", "ar", null, null, "{}", ["full", "full-a"], new string('s', 400), true, 0, "{}", 1, TestClock.Start);
        p.ServedBy.Length.ShouldBe(FormatProposal.ServedByLength);
        p.Examples.ShouldBe("full,full-a");
    }

    [Fact]
    public void Post_features_are_counts_from_contents_detail()
    {
        var post = JsonDocument.Parse("""
            { "id": 7, "categoryId": "12",
              "document": { "schemaId": "post.news", "content": { "headline": "سيول في الإسكندرية", "video": "https://v/1" },
                "children": [
                  { "schemaId": "block.body", "content": { "text": "<p>أغرقت الأمطار الغزيرة شوارع المدينة</p>" }, "children": [
                    { "schemaId": "block.image", "content": {} },
                    { "schemaId": "block.quote", "content": { "text": "قال المتحدث" } } ] } ] },
              "contents": [ { "fieldKey": "media.gallery", "content": {} } ] }
            """).RootElement;

        var features = PostFeatures.Read(post, "ar");

        features.Kind.ShouldBe("post.news");
        features.CategoryId.ShouldBe("12");
        features.Words.ShouldBe(10);
        features.Images.ShouldBe(1);
        features.Videos.ShouldBe(1);
        features.Quotes.ShouldBe(1);
        features.Galleries.ShouldBe(1);
        features.Length.ShouldBe("short");
        features.ToJson().ShouldNotContain("الإسكندرية");
    }

    [Theory]
    [InlineData("post.article")]
    [InlineData("post.news")]
    [InlineData("post.review")]
    [InlineData("post.blog")]
    [InlineData("post.video")]
    [InlineData("post.reportage")]
    [InlineData("post.photo-story")]
    [InlineData("post.other")]
    public void The_starter_page_of_every_starter_kind_passes_the_page_rules(string key)
    {
        var kind = KindShape.FromSnapshot(JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "kinds", key + ".json"))).RootElement);

        var trees = StarterExample.For(kind);

        DisplayTreeCheck.Check(kind, "full", trees).Where(i => !i.Warning).ShouldBeEmpty();
        DisplayTreeCheck.ShowsBody(trees["default"]!.AsObject()).ShouldBeTrue();
        trees["default"]!.ToJsonString().ShouldNotContain("seoTitle");
    }

    [Fact]
    public async Task A_tenant_without_page_displays_gets_the_starter_page_as_its_example()
    {
        var reads = Substitute.For<IReadRepository<FormatProposal>>();
        reads.ListAsync(Arg.Any<ISpecification<FormatProposal>>(), Arg.Any<CancellationToken>()).Returns([]);
        _displays.ListAsync("post.news", Caller, Arg.Any<CancellationToken>())
            .Returns([new DisplaySummary("card", new Dictionary<string, string>(), 1, false, TestClock.Start, 1)]);

        var examples = await new TenantFormatExamples(_displays, reads).FindAsync(new FormatContext(News, null, "ar", null), 3, Caller, CancellationToken.None);

        var starter = examples.Single();
        starter.Source.ShouldBe(ExampleSources.Starter);
        starter.Key.ShouldBe(StarterExample.Key);
        DisplayModel.IsPageKey(starter.Key).ShouldBeFalse();
        starter.Title["ar"].ShouldBe("الصفحة المبدئية");
    }

    [Fact]
    public async Task Examples_are_published_pages_standard_first_then_kept_proposals_then_drafts()
    {
        var reads = Substitute.For<IReadRepository<FormatProposal>>();
        var kept = FormatProposal.Create("k1", "j", "u", "post.news", 3, "full-kept", """{"en":"Kept"}""", "ar", null, null, "{}", [], "s", true, 0, "{}", 1, TestClock.Start);
        kept.Apply(Trees(ValidTree()).ToJsonString(), 0, TestClock.Start);
        reads.ListAsync(Arg.Any<ISpecification<FormatProposal>>(), Arg.Any<CancellationToken>()).Returns([kept]);
        _displays.ListAsync("post.news", Caller, Arg.Any<CancellationToken>()).Returns([
            new DisplaySummary("card", new Dictionary<string, string>(), 1, false, TestClock.Start, 1),
            new DisplaySummary("full-draft", new Dictionary<string, string>(), 0, true, TestClock.Start.AddDays(2), 1),
            new DisplaySummary("full-visual", new Dictionary<string, string>(), 2, false, TestClock.Start.AddDays(1), 1),
            new DisplaySummary("full", new Dictionary<string, string>(), 1, false, TestClock.Start, 1)]);
        _displays.GetAsync("post.news", Arg.Any<string>(), Arg.Any<bool>(), Caller, Arg.Any<CancellationToken>())
            .Returns(call => new DisplayTreesOf(call.ArgAt<string>(1), new Dictionary<string, string>(), call.ArgAt<bool>(2), 1, Trees(ValidTree())));

        var examples = await new TenantFormatExamples(_displays, reads).FindAsync(new FormatContext(News, null, "ar", null), 4, Caller, CancellationToken.None);

        examples.Select(e => (e.Key, e.Source)).ShouldBe([
            ("full", ExampleSources.Published), ("full-visual", ExampleSources.Published),
            ("full-kept", ExampleSources.Kept), ("full-draft", ExampleSources.Draft)]);
        (await new TenantFormatExamples(_displays, reads).FindAsync(new FormatContext(News, null, "ar", null), 1, Caller, CancellationToken.None))
            .Single().Key.ShouldBe("full");
    }
}
