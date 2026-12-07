using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Training;

public sealed class DatasetExportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private const string Draft = "{\"description\":\"Heavy rain flooded the coast.\"}";

    private static AiFeedback Record(string input = "Floods hit the coast", TrainingConsent consent = TrainingConsent.OwnAdapter, string disposition = "accepted",
        string culture = "en", bool external = false, string? final = null, string? summary = null, DateTimeOffset? at = null, int retentionDays = 365,
        string draft = Draft, string user = "u1", int? postId = null, string? hash = null)
    {
        var kept = disposition != FeedbackDispositions.Rejected;
        return AiFeedback.Capture(Guid.NewGuid().ToString("N"), "p1", user, "seo", "values", "post.news", culture, hash ?? FeedbackShape.Hash(input),
            summary ?? input, draft, kept ? final ?? (disposition == "edited" ? "{\"description\":\"Floods.\"}" : draft) : null, disposition, "ollama:qwen3:8b", external,
            consent, at ?? Now.AddDays(-1), retentionDays, postId);
    }

    private static DatasetExport Export(IEnumerable<AiFeedback> records, TrainingConsent level = TrainingConsent.OwnAdapter,
        DatasetFilters? filters = null, int max = 100, IReadOnlyDictionary<int, ExportPost?>? posts = null, long maxChars = 0, int context = 6000)
    {
        filters ??= new DatasetFilters(level);
        return DatasetExporter.Write("seo", 1, DatasetExporter.Select(records, filters, max, Now), filters,
            posts ?? new Dictionary<int, ExportPost?>(), context, maxChars, Now);
    }

    /// <summary>A post as Content returns it, and the record of a suggestion made for it while it had that text.</summary>
    private static (ExportPost Post, AiFeedback Record) Pair(int id, string title, string[] texts, string summary = "summary")
    {
        var empty = JsonSerializer.SerializeToElement(new { });
        var post = DatasetExporter.ToExport(new soft.square.net.WebApi.Modules.Ai.UseCases.Seo.PostForAi(id, 1, title, "post.news", 1, empty, empty, texts));
        return (post, Record($"input {id}", summary: summary, postId: id, hash: post.InputHash));
    }

    private static List<JsonElement> Lines(DatasetExport export) =>
        [.. export.Content.TrimEnd('\n').Split('\n').Select(l => JsonDocument.Parse(l).RootElement)];

    [Fact]
    public void Records_without_consent_at_capture_are_excluded_whatever_the_tenant_allows_now()
    {
        var export = Export([Record("a", TrainingConsent.None), Record("b", TrainingConsent.OwnAdapter), Record("c", TrainingConsent.Contribute)]);

        export.RecordCount.ShouldBe(2);
        export.Excluded.NoConsent.ShouldBe(1);
        export.Content.ShouldNotContain("\"input\":\"a\"");
    }

    [Fact]
    public void A_contribute_dataset_takes_only_records_captured_under_contribute()
    {
        var export = Export([Record("a", TrainingConsent.OwnAdapter), Record("b", TrainingConsent.Contribute)], TrainingConsent.Contribute);

        export.RecordCount.ShouldBe(1);
        export.Excluded.NoConsent.ShouldBe(1);
    }

    [Fact]
    public void Rejected_external_expired_and_filtered_records_are_left_out_and_counted()
    {
        var export = Export([
            Record("kept"), Record("rej", disposition: "rejected"), Record("ext", external: true),
            Record("old", at: Now.AddDays(-400), retentionDays: 365), Record("ar", culture: "ar")],
            filters: new DatasetFilters(TrainingConsent.OwnAdapter, Cultures: ["en"]));

        export.RecordCount.ShouldBe(1);
        export.Excluded.ShouldBe(new ExclusionCounts(Expired: 1, NoConsent: 0, External: 1, Disposition: 1, Filtered: 1, Sensitive: 0, Duplicate: 0, OverLimit: 0));
    }

    [Theory]
    [InlineData("Contact editor@example.com for the story")]
    [InlineData("Call +44 20 7946 0958 now")]
    [InlineData("token sk-live_abcdefghijklmnop1234")]
    public void A_record_whose_text_redaction_would_change_is_left_out_whole(string text)
    {
        var export = Export([Record("clean"), Record("dirty", summary: text), Record("dirty2", final: $"{{\"description\":\"{text}\"}}")]);

        export.RecordCount.ShouldBe(1);
        export.Excluded.Sensitive.ShouldBe(2);
        export.Content.ShouldNotContain("example.com");
        export.Content.ShouldNotContain("sk-live");
        export.Content.ShouldNotContain("7946");
    }

    [Fact]
    public void The_same_input_decided_twice_keeps_the_newest()
    {
        var export = Export([
            Record("same", at: Now.AddDays(-5), final: "{\"description\":\"old\"}", disposition: "edited"),
            Record("same", at: Now.AddDays(-1), final: "{\"description\":\"new\"}", disposition: "edited")]);

        export.RecordCount.ShouldBe(1);
        export.Excluded.Duplicate.ShouldBe(1);
        export.Content.ShouldContain("new");
        export.Content.ShouldNotContain("\"old\"");
    }

    [Fact]
    public void A_line_holds_no_user_job_or_tenant_identity_and_an_edited_pair_carries_the_draft()
    {
        var export = Export([Record("one", user: "user-secret-77", disposition: "edited"), Record("two")]);

        export.Content.ShouldNotContain("user-secret-77");
        var lines = export.Content.TrimEnd('\n').Split('\n').Select(l => JsonDocument.Parse(l).RootElement).ToList();
        lines.Count.ShouldBe(2);
        lines.Single(l => l.GetProperty("disposition").GetString() == "edited").TryGetProperty("draft", out _).ShouldBeTrue();
        lines.Single(l => l.GetProperty("disposition").GetString() == "accepted").TryGetProperty("draft", out _).ShouldBeFalse();
        var allowed = new[] { "culture", "postKind", "input", "title", "texts", "output", "draft", "disposition" };
        lines.SelectMany(l => l.EnumerateObject().Select(p => p.Name)).ShouldAllBe(n => allowed.Contains(n));
    }

    [Fact]
    public void Equal_data_makes_equal_bytes_and_the_manifest_carries_the_hash_and_counts()
    {
        var records = new[] { Record("b"), Record("a"), Record("c", culture: "ar") };

        var first = Export(records);
        var second = Export(records.Reverse());

        second.Content.ShouldBe(first.Content);
        second.ContentHash.ShouldBe(first.ContentHash);
        var manifest = JsonDocument.Parse(first.Manifest).RootElement;
        manifest.GetProperty("contentHash").GetString().ShouldBe(first.ContentHash);
        manifest.GetProperty("records").GetInt32().ShouldBe(3);
        manifest.GetProperty("perCulture").GetProperty("ar").GetInt32().ShouldBe(1);
        manifest.GetProperty("consentLevel").GetString().ShouldBe("own-adapter");
    }

    [Fact]
    public void Only_the_newest_pairs_up_to_the_limit_are_kept()
    {
        var export = Export([Record("old", at: Now.AddDays(-9)), Record("mid", at: Now.AddDays(-5)), Record("new", at: Now.AddDays(-1))], max: 2);

        export.RecordCount.ShouldBe(2);
        export.Excluded.OverLimit.ShouldBe(1);
        export.Content.ShouldNotContain("\"input\":\"old\"");
    }

    // ---- the whole text (data quality) -----------------------------------------------------------------------------------

    [Fact]
    public void A_pair_carries_the_posts_whole_text_while_its_hash_is_still_the_one_the_model_saw()
    {
        var (post, record) = Pair(7, "<b>Floods</b> hit the coast", ["<p>Heavy rain flooded the coast on Monday.</p>", "Roads were closed."]);

        var export = Export([record], posts: new Dictionary<int, ExportPost?> { [7] = post });

        export.Inputs.FullText.ShouldBe(1);
        var line = Lines(export).ShouldHaveSingleItem();
        line.GetProperty("title").GetString().ShouldBe("Floods hit the coast");
        line.GetProperty("texts").EnumerateArray().Select(t => t.GetString()).ShouldBe(["Heavy rain flooded the coast on Monday.", "Roads were closed."]);
        line.GetProperty("input").GetString().ShouldBe("summary");
        line.TryGetProperty("postId", out _).ShouldBeFalse(); // the pair names no post
        JsonDocument.Parse(export.Manifest).RootElement.GetProperty("format").GetString().ShouldBe("modularblazor.ai.dataset/2");
    }

    [Fact]
    public void A_post_changed_since_keeps_the_summary_and_a_deleted_one_drops_the_pair()
    {
        var (changedPost, changed) = Pair(1, "Floods", ["Old text."]);
        var (_, gone) = Pair(2, "Storm", ["Text."]);
        var edited = changedPost with { Texts = ["New text, edited after the suggestion."], InputHash = "something-else" };

        var export = Export([changed, gone, Record("older record without a post id")],
            posts: new Dictionary<int, ExportPost?> { [1] = edited, [2] = null });

        export.RecordCount.ShouldBe(2);
        export.Excluded.PostGone.ShouldBe(1);
        export.Inputs.ShouldBe(new InputCounts(FullText: 0, Changed: 1, NoPost: 1, SensitiveText: 0, OverBudget: 0));
        Lines(export).Count(l => l.TryGetProperty("texts", out var _)).ShouldBe(0);
        export.Content.ShouldNotContain("edited after");
    }

    [Fact]
    public void Whole_text_that_redaction_would_change_is_not_included_the_clean_summary_is()
    {
        var (post, record) = Pair(3, "Floods", ["Clean start.", "Call +44 20 7946 0958 for details."]);

        var export = Export([record], posts: new Dictionary<int, ExportPost?> { [3] = post });

        export.RecordCount.ShouldBe(1);
        export.Inputs.SensitiveText.ShouldBe(1);
        export.Content.ShouldNotContain("7946");
        Lines(export).ShouldHaveSingleItem().TryGetProperty("texts", out _).ShouldBeFalse();
    }

    [Fact]
    public void The_whole_text_is_cut_as_the_prompt_cuts_it_and_the_dataset_stops_adding_whole_texts_at_its_size_limit()
    {
        var longText = string.Concat(Enumerable.Repeat("Rain fell all day. ", 100)); // 1900 characters
        var (a, first) = Pair(4, "A", [longText, "never reached"]);
        var (b, second) = Pair(5, "B", [longText]);

        var cut = Export([first], posts: new Dictionary<int, ExportPost?> { [4] = a }, context: 600);
        var texts = Lines(cut).Single().GetProperty("texts").EnumerateArray().Select(t => t.GetString()!).ToList();
        texts.ShouldHaveSingleItem().ShouldEndWith(" …");
        texts[0].Length.ShouldBeLessThan(600);

        var limited = Export([first, second], posts: new Dictionary<int, ExportPost?> { [4] = a, [5] = b }, maxChars: 2500);
        limited.Inputs.FullText.ShouldBe(1);
        limited.Inputs.OverBudget.ShouldBe(1);
    }
}
