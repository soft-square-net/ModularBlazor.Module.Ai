using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

/// <summary>The body of <c>POST /seo/optimize</c>: the post, and the language to write in (<c>ar</c> or <c>en</c>).</summary>
public sealed record SeoRequest(int PostId, string Culture);

/// <summary>
/// Proposes the values of a post's <c>seo</c> value group:
/// <list type="number">
/// <item>reads the post from Content and its root field's content schema from DynamicFields (as the caller);</item>
/// <item>takes the schema of the <c>seo</c> group only (<see cref="GroupSchema"/>) and asks the model for exactly that,
/// as structured output (the provider constrains the answer to the schema);</item>
/// <item>puts the proposal into the post's root values and lets DynamicFields check them (Tier 0); when the check finds
/// issues in the seo values, asks once more with the issues;</item>
/// <item>returns a <c>values</c> patch with the proposal and the current values (for the diff), a <c>keywords</c> patch
/// of candidate names when the group has Keyword values, each with the concepts Keywords matched to it
/// (<c>POST /api/keywords/concepts/match</c>, as the caller; without Keywords the names stay hints), and any issues
/// left.</item>
/// </list>
/// Values that are chosen, not written (keywords, files, categories, lookups), are never in the model's answer: the editor
/// chooses them with their lookup in DynamicFields' editor. Nothing is written: the editor applies the patch in that
/// editor, and the panel saves it through Content.
/// </summary>
public sealed class SeoCapability(IPostReader posts, IFieldCatalog fields, IKeywordMatcher keywords, IOptions<AiOptions> options,
    IFeedbackExamples? fewShot = null) : IAiCapability
{
    private const int MaxAttempts = 2;

    public string Key => Capabilities.Seo;

    public ModelPriority Priority => ModelPriority.Structured;

    public async Task<CapabilityOutcome> RunAsync(CapabilityRun run, CancellationToken ct)
    {
        var request = run.Request.Deserialize<SeoRequest>(JsonSerializerOptions.Web)
                      ?? throw new CapabilityException("The request is empty.");
        var culture = string.IsNullOrWhiteSpace(request.Culture) ? "ar" : request.Culture.Trim().ToLowerInvariant();

        var post = await posts.GetAsync(request.PostId, run.Caller, ct)
                   ?? throw new CapabilityException($"Post {request.PostId} was not found, or you may not see it.");
        var schema = await fields.ContentSchemaAsync(post.FieldKey, post.FieldVersion, run.Caller, ct)
                     ?? throw new CapabilityException($"The post's field '{post.FieldKey}' v{post.FieldVersion} is not published in DynamicFields.");
        if (GroupSchema.Extract(schema, GroupSchema.SeoGroup) is not { } group)
            return new CapabilityOutcome([], [new AiIssue("no-seo-group", $"Posts of kind '{post.FieldKey}' have no search and sharing (seo) values.")]);

        var current = GroupSchema.Pick(post.RootContent, group.Keys);
        IReadOnlyList<string> answerKeys = group.KeywordKeys.Count > 0 ? [.. group.Keys, GroupSchema.KeywordLabels] : group.Keys;
        var summary = FewShotPrompt.Summary(post.Title, post.Texts.Select(SeoPrompt.Clean));
        var context = new FeedbackContext(post.FieldKey, culture, summary,
            FeedbackShape.Hash(post.Title + Environment.NewLine + string.Join(Environment.NewLine, post.Texts)));
        var examples = fewShot is null ? [] : await fewShot.ForAsync(Key, PatchTargets.Values, culture, post.FieldKey, summary, ct);
        var messages = SeoPrompt.Build(post, current, group.Schema, culture, options.Value.MaxContextChars, examples).ToList();
        var chatOptions = new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonSerializer.SerializeToElement(group.Schema), "seo_values",
                "The search and sharing values of a news post."),
            Temperature = 0.3f,
            MaxOutputTokens = 1024
        };

        JsonObject? answer = null;
        IReadOnlyList<FieldIssue> issues = [];
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (attempt > 1) run.Output.Append(Environment.NewLine);
            var text = await AskAsync(run, messages, chatOptions, ct);
            answer = Parse(text, answerKeys);
            if (answer is null)
            {
                issues = [new FieldIssue("/content", "The model's answer was not a JSON object.")];
                messages.Add(new ChatMessage(ChatRole.Assistant, text));
                messages.Add(SeoPrompt.Repair(issues));
                continue;
            }

            // Only the written values are checked; keywords, files, categories and lookups are chosen by the editor.
            if (group.Keys.Count == 0) { issues = []; break; }
            var merged = GroupSchema.Merge(post.RootContent, answer, group.Keys);
            issues = OnlyAbout(await fields.ValidateAsync(post.FieldKey, post.FieldVersion, merged, post.RootStyle, run.Caller, ct), group.Keys);
            if (issues.Count == 0) break;
            messages.Add(new ChatMessage(ChatRole.Assistant, text));
            messages.Add(SeoPrompt.Repair(issues));
        }

        var left = issues.Select(i => new AiIssue("invalid", i.Message, i.Path)).ToList();
        if (answer is null) return new CapabilityOutcome([], left, Invalid: true, Context: context);

        var patches = new List<SuggestionPatch>();
        if (group.Keys.Count > 0)
        {
            var proposal = new JsonObject();
            foreach (var key in group.Keys)
                if (answer.TryGetPropertyValue(key, out var value)) proposal[key] = value?.DeepClone();
            patches.Add(new SuggestionPatch(
                Id: Guid.NewGuid().ToString("N"),
                Target: PatchTargets.Values,
                PostId: post.Id,
                BaseVersion: post.Version,
                Values: new ValuesPatch(GroupSchema.SeoGroup, NodeId: null, post.FieldKey, post.FieldVersion, culture,
                    JsonSerializer.SerializeToElement(proposal), JsonSerializer.SerializeToElement(current), GroupSchema.Titles(group)),
                Rationale: left.Count == 0 ? null : "Some values still fail DynamicFields' check; edit them before saving."));
        }

        var labels = GroupSchema.Labels(answer);
        if (group.KeywordKeys.Count > 0 && labels.Count > 0)
        {
            IReadOnlyList<KeywordCandidate> candidates = [.. labels.Select(l => new KeywordCandidate(l, culture))];
            var matches = KeywordMatching.Request(candidates, culture) is { } match
                ? await keywords.MatchAsync(match, run.Caller, ct)
                : null;
            var keywordsPatch = KeywordMatching.Apply(candidates, KeywordMatching.Fields(schema, group.KeywordKeys), matches);
            patches.Add(new SuggestionPatch(
                Id: Guid.NewGuid().ToString("N"),
                Target: PatchTargets.Keywords,
                PostId: post.Id,
                BaseVersion: post.Version,
                Keywords: keywordsPatch,
                Rationale: keywordsPatch.Matched
                    ? "Names, with the concepts Keywords found for them; the editor chooses the concepts."
                    : "Names to look for with the Keywords picker; the editor chooses the concepts."));
        }

        return new CapabilityOutcome(patches, left, Invalid: left.Count > 0, Context: context);
    }

    private static async Task<string> AskAsync(CapabilityRun run, IReadOnlyList<ChatMessage> messages, ChatOptions chatOptions, CancellationToken ct)
    {
        var text = new StringBuilder();
        await foreach (var update in run.Chat.GetStreamingResponseAsync(messages, chatOptions, ct))
        {
            if (update.Text is { Length: > 0 } chunk)
            {
                text.Append(chunk);
                run.Output.Append(chunk);
            }

            foreach (var usage in update.Contents.OfType<UsageContent>()) run.Usage.Add(usage.Details);
        }

        return text.ToString();
    }

    /// <summary>The answer as a JSON object with only the group's keys; null when it is not one (code fences are tolerated).</summary>
    public static JsonObject? Parse(string answer, IReadOnlyList<string> keys)
    {
        var text = answer.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var start = text.IndexOf('\n');
            var end = text.LastIndexOf("```", StringComparison.Ordinal);
            text = start >= 0 && end > start ? text[(start + 1)..end].Trim() : text.Trim('`');
        }

        try
        {
            if (JsonNode.Parse(text) is not JsonObject parsed) return null;
            var picked = new JsonObject();
            foreach (var key in keys)
                if (parsed.TryGetPropertyValue(key, out var value))
                    picked[key] = value?.DeepClone();
            return picked;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The issues about the group's values (<c>/content/{key}...</c>); issues elsewhere in the post are not the suggestion's.</summary>
    public static IReadOnlyList<FieldIssue> OnlyAbout(IReadOnlyList<FieldIssue> issues, IReadOnlyList<string> keys) =>
        [.. issues.Where(i => keys.Any(k => i.Path == $"/content/{k}" || i.Path.StartsWith($"/content/{k}/", StringComparison.Ordinal)))];
}

/// <summary>POST /seo/optimize: start an SEO job for a post (202 with the job id; the suggestion arrives with <c>ai.done</c>).</summary>
public sealed record StartSeoCommand(SeoRequest Request, CallerCredentials Caller) : ICommand<Result<JobStarted>>;

public sealed class StartSeoHandler(JobStarter starter) : ICommandHandler<StartSeoCommand, Result<JobStarted>>
{
    public async ValueTask<Result<JobStarted>> Handle(StartSeoCommand command, CancellationToken ct)
    {
        if (command.Request.PostId <= 0)
            return Result<JobStarted>.Invalid(new ValidationError(nameof(SeoRequest.PostId), "Name the post."));
        if (command.Request.Culture is not ({ Length: 2 } or { Length: 5 }))
            return Result<JobStarted>.Invalid(new ValidationError(nameof(SeoRequest.Culture), "The culture is a language code such as 'ar' or 'en'."));
        return await starter.StartAsync(Capabilities.Seo, command.Request, command.Caller, ct);
    }
}
