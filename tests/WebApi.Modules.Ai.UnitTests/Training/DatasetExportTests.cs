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
        string draft = Draft, string user = "u1")
    {
        var kept = disposition != FeedbackDispositions.Rejected;
        return AiFeedback.Capture(Guid.NewGuid().ToString("N"), "p1", user, "seo", "values", "post.news", culture, FeedbackShape.Hash(input),
            summary ?? input, draft, kept ? final ?? (disposition == "edited" ? "{\"description\":\"Floods.\"}" : draft) : null, disposition, "ollama:qwen3:8b", external,
            consent, at ?? Now.AddDays(-1), retentionDays);
    }

    private static DatasetExport Export(IEnumerable<AiFeedback> records, TrainingConsent level = TrainingConsent.OwnAdapter,
        DatasetFilters? filters = null, int max = 100) =>
        DatasetExporter.Build("seo", 1, records, filters ?? new DatasetFilters(level), max, Now);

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
        var allowed = new[] { "culture", "postKind", "input", "output", "draft", "disposition" };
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
}
