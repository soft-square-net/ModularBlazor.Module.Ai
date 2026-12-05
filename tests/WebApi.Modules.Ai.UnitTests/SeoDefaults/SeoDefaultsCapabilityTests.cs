using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.SeoDefaults;
using ScriptedChat = soft.square.net.WebApi.Modules.Ai.UnitTests.Formats.FormatCapabilityTests.ScriptedChat;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.SeoDefaults;

/// <summary>The <c>seo-defaults</c> capability (W9 P2), with a scripted model and a fake DynamicFields: nothing is called.</summary>
public sealed class SeoDefaultsCapabilityTests
{
    private static readonly KindShape News = new("post.news", 3, "News story", "NewsArticle",
        [
            new KindProperty("headline", "Headline", "Text", "headline"),
            new KindProperty("description", "Summary", "Text", "description", Group: "seo"),
            new KindProperty("section", "Section", "Term", "articleSection"),
            new KindProperty("seoTitle", "SEO title", "Text", null, Group: "seo")
        ], []);

    private const string Good = """
        { "title": "{headline} | {site}", "description": "{summary}", "shareTitle": "{headline}",
          "shareDescription": "{section}: {summary}", "reasons": "العنوان يبدأ بالعنوان الرئيسي." }
        """;

    [Fact]
    public async Task Proposes_the_templates_that_differ_from_the_builders()
    {
        var chat = new ScriptedChat(Good);
        var outcome = await Capability(News).RunAsync(
            Run(chat, new SeoDefaultsRequest("post.news", "ar", Title: "{headline} | {site}", Description: "{headline}")), CancellationToken.None);

        outcome.Invalid.ShouldBeFalse();
        var patch = outcome.Patches.ShouldHaveSingleItem();
        patch.Target.ShouldBe(PatchTargets.SeoDefaults);
        patch.BaseVersion.ShouldBe(3);
        patch.Rationale.ShouldBe("العنوان يبدأ بالعنوان الرئيسي.");
        patch.SeoDefaults!.Kind.ShouldBe("post.news");
        patch.SeoDefaults.Templates.Select(t => (t.Template, t.Current, t.Value)).ShouldBe([
            ("description", "{headline}", "{summary}"),
            ("shareTitle", null, "{headline}"),
            ("shareDescription", null, "{section}: {summary}")
        ]); // the title is already the same
    }

    [Fact]
    public async Task The_model_gets_the_tokens_the_kind_and_the_templates_as_data()
    {
        var chat = new ScriptedChat(Good);
        await Capability(News).RunAsync(Run(chat, new SeoDefaultsRequest("post.news", "en", Title: "{headline}")), CancellationToken.None);
        var messages = chat.Asked.Single();
        messages[0].Text.ShouldContain("{headline}, {site}, {section}, {summary}, {author}, {date}");
        messages[0].Text.ShouldContain("write no words in any language");
        messages[0].Text.ShouldContain("in English");
        messages[1].Text.ShouldContain("Kind: News story (NewsArticle)");
        messages[1].Text.ShouldContain("Section [articleSection]");
        messages[1].Text.ShouldNotContain("SEO title"); // search-only values are not shown
        messages[1].Text.ShouldContain("- title: {headline}");
        messages[1].Text.ShouldContain("- description: (none)");
    }

    [Fact]
    public async Task Unknown_tokens_words_and_a_title_without_the_headline_get_one_repair_round()
    {
        var chat = new ScriptedChat("""
            { "title": "{site}", "description": "{lede}", "shareTitle": "Read {headline}", "shareDescription": "{summary}", "reasons": "" }
            """, Good);
        var outcome = await Capability(News).RunAsync(Run(chat, new SeoDefaultsRequest("post.news", "ar")), CancellationToken.None);

        chat.Asked.Count.ShouldBe(2);
        var repair = chat.Asked[1].Last().Text;
        repair.ShouldContain("title: The title must contain {headline}.");
        repair.ShouldContain("description: Unknown tokens: {lede}.");
        repair.ShouldContain("shareTitle: It has words");
        outcome.Patches.Single().SeoDefaults!.Templates.Count.ShouldBe(4);
    }

    [Fact]
    public async Task A_template_still_wrong_after_the_repair_is_left_out()
    {
        var bad = """{ "title": "{headline} | {site}", "description": "{lede}", "shareTitle": "", "shareDescription": "", "reasons": "" }""";
        var outcome = await Capability(News).RunAsync(Run(new ScriptedChat(bad), new SeoDefaultsRequest("post.news", "ar")), CancellationToken.None);
        outcome.Patches.Single().SeoDefaults!.Templates.ShouldHaveSingleItem().Template.ShouldBe("title");
    }

    [Fact]
    public async Task Nothing_to_suggest_and_a_kind_the_caller_cannot_see()
    {
        var same = await Capability(News).RunAsync(Run(new ScriptedChat(Good), new SeoDefaultsRequest("post.news", "ar",
            "{headline} | {site}", "{summary}", "{headline}", "{section}: {summary}")), CancellationToken.None);
        same.Patches.ShouldBeEmpty();
        same.Issues.Single().Code.ShouldBe("nothing");

        await Should.ThrowAsync<CapabilityException>(() =>
            Capability(null).RunAsync(Run(new ScriptedChat(Good), new SeoDefaultsRequest("post.x", "ar")), CancellationToken.None));

        var invalid = await Capability(News).RunAsync(Run(new ScriptedChat("not json"), new SeoDefaultsRequest("post.news", "ar")), CancellationToken.None);
        invalid.Invalid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("title", "{headline} | {site}", null)]
    [InlineData("title", "{headline} – {section} · {date}", null)]
    [InlineData("description", "", null)]
    [InlineData("title", "", "The title is empty.")]
    [InlineData("description", "{summary} {foo}", "Unknown tokens: {foo}.")]
    [InlineData("shareTitle", "اقرأ {headline}", "It has words; use only tokens and separators.")]
    public void Each_template_is_checked(string template, string value, string? problem) =>
        SeoDefaultsCapability.Check(template, value).ShouldBe(problem);

    [Fact]
    public async Task The_start_command_checks_the_request()
    {
        var handler = new StartSeoDefaultsHandler(null!);
        var caller = new CallerCredentials("Bearer t", "acme");
        (await handler.Handle(new StartSeoDefaultsCommand(new SeoDefaultsRequest("", "ar"), caller), CancellationToken.None)).Status.ShouldBe(ResultStatus.Invalid);
        (await handler.Handle(new StartSeoDefaultsCommand(new SeoDefaultsRequest("post.news", "arabic"), caller), CancellationToken.None)).Status.ShouldBe(ResultStatus.Invalid);
        (await handler.Handle(new StartSeoDefaultsCommand(new SeoDefaultsRequest("post.news", "ar", new string('x', 301)), caller), CancellationToken.None))
            .Status.ShouldBe(ResultStatus.Invalid);
        Capabilities.IsKnown("seo-defaults").ShouldBeTrue();
        Capabilities.IsStructured("seo-defaults").ShouldBeTrue();
    }

    private static SeoDefaultsCapability Capability(KindShape? kind) => new(new Kinds(kind));

    private static CapabilityRun Run(Microsoft.Extensions.AI.IChatClient chat, SeoDefaultsRequest request) => new(
        new AiJob("j1", "acme", "u1", "seo-defaults", new RouteDecision("ollama", null, "http://ollama:11434", "qwen3:8b", false, null, null), TestClock.Start),
        JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web),
        new CallerCredentials("Bearer t", "acme"), chat, new Output(), new UsageTally());

    private sealed class Kinds(KindShape? kind) : IKindReader
    {
        public Task<KindShape?> GetAsync(string fieldKey, int? version, CallerCredentials caller, CancellationToken ct) => Task.FromResult(kind);
    }

    private sealed class Output : IJobOutput
    {
        public void Append(string text) { }
    }
}
