using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Compose;

/// <summary>
/// Writes or rewrites one text value of a post or content, streamed as the model writes it:
/// <list type="number">
/// <item>reads the value from Content as the caller (its text, the version and what they may do to rich text) and the post
/// (title and text, for context);</item>
/// <item>asks the grounding source for a few capped passages of related posts (Search); none is fine;</item>
/// <item>streams the model's text to the job's output (the runner batches it to the user's live topic) with the reasoning of
/// thinking models removed;</item>
/// <item>cleans the answer to what the caller may write (plain text, or the HTML tags their rich text right allows) and returns it
/// as a <c>text</c> patch with the version it was written for.</item>
/// </list>
/// Nothing is saved: the editor applies the patch (<c>POST /compose/apply</c>), which saves through Content as the editor.
/// </summary>
public sealed class ComposeCapability(IPostReader posts, IComposeValues values, IGroundingSource grounding, IOptions<AiOptions> options) : IAiCapability
{
    public string Key => Capabilities.Compose;

    /// <summary>Someone watches the text appear: ahead of structured and background work at the GPU gate.</summary>
    public ModelPriority Priority => ModelPriority.Interactive;

    public async Task<CapabilityOutcome> RunAsync(CapabilityRun run, CancellationToken ct)
    {
        var request = run.Request.Deserialize<ComposeRequest>(JsonSerializerOptions.Web)
                      ?? throw new CapabilityException("The request is empty.");
        var culture = string.IsNullOrWhiteSpace(request.Culture) ? "ar" : request.Culture.Trim().ToLowerInvariant();

        var found = await values.ReadAsync(request.PostId, request.Part, request.Key, run.Caller, ct);
        if (found.Values.Count == 0) return Refused(found.Code ?? "not-found", found.Message ?? "That value cannot be written by the assistant.");
        if (found.Values.Count > 1)
            return Refused("choose-value", "This part has more than one text value; choose which one to write.");
        var value = found.Values[0];

        if (Check(request, value) is { } issue) return new CapabilityOutcome([], [issue]);

        var post = await posts.GetAsync(request.PostId, run.Caller, ct)
                   ?? throw new CapabilityException($"Post {request.PostId} was not found, or you may not see it.");
        var passages = await PassagesAsync(request, post, value, culture, run.Caller, ct);

        var messages = ComposePrompt.Build(request with { Culture = culture }, value, post, passages, options.Value.MaxContextChars);
        var chatOptions = new ChatOptions
        {
            Temperature = request.Mode == TextModes.Rephrase ? 0.4f : 0.6f,
            MaxOutputTokens = 1500,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(ComposePrompt.Schema, "text", "The text.")
        };

        // The answer is {"text": "..."} (a grammar-constrained shape, so no reasoning can come first): the text value is read out of
        // the JSON as it arrives and streamed. A model that ignores the shape is read as plain text, once it has finished.
        var answer = new StringBuilder();
        var raw = new StringBuilder();
        var think = new ThinkFilter();
        var json = new JsonTextStream();
        await foreach (var update in run.Chat.GetStreamingResponseAsync(messages, chatOptions, ct))
        {
            if (update.Text is { Length: > 0 } piece && think.Push(piece) is { Length: > 0 } shown)
            {
                raw.Append(shown);
                if (json.Push(shown) is { Length: > 0 } words)
                {
                    answer.Append(words);
                    run.Output.Append(words);
                }
            }

            foreach (var usage in update.Contents.OfType<UsageContent>()) run.Usage.Add(usage.Details);
        }
        if (think.Flush() is { Length: > 0 } rest)
        {
            raw.Append(rest);
            if (json.Push(rest) is { Length: > 0 } words)
            {
                answer.Append(words);
                run.Output.Append(words);
            }
        }
        if (!json.Started && raw.ToString().Trim() is { Length: > 0 } plain)
        {
            answer.Append(plain);
            run.Output.Append(plain);
        }

        var text = ComposePrompt.Finish(answer.ToString(), value);
        if (RichTextRules.Plain(text).Length == 0)
            return new CapabilityOutcome([], [new AiIssue("empty-answer", "The model wrote nothing; try again, or with more to go on.")], Invalid: true);

        var issues = new List<AiIssue>();
        if (value.MaxLength is { } max && Length(text, value) > max)
            issues.Add(new AiIssue("too-long", $"The text is longer than the {max} characters this value allows; shorten it before applying.", value.Key));

        var patch = new SuggestionPatch(
            Id: Guid.NewGuid().ToString("N"),
            Target: PatchTargets.Text,
            PostId: value.PostId,
            BaseVersion: value.BaseVersion,
            Text: new TextPatch(value.Part, value.Key, value.Label, request.Mode, culture, value.RichText, LevelName(value.Level), text,
                value.Current, value.MaxLength),
            Rationale: passages.Count > 0 ? $"Grounded in {passages.Count} related post(s)." : null);
        return new CapabilityOutcome([patch], issues, Invalid: issues.Count > 0);
    }

    /// <summary>The rules that stop a request before any model call (also used to check an apply).</summary>
    public static AiIssue? Check(ComposeRequest request, ComposeValue value)
    {
        if (!TextModes.IsKnown(request.Mode)) return new AiIssue("bad-mode", "The mode is compose or rephrase.");
        if (value.RichText && value.Level == RichLevel.None)
            return new AiIssue("no-richtext-right", "You may not change rich text here (content.richtext.basic or content.richtext.full), so the assistant cannot write it for you.", value.Key);
        if (value.RichText && value.Level == RichLevel.Basic && RichTextRules.HasFullFormatting(value.Current))
            return new AiIssue("richtext-formatting", "This text has links, headings, lists or quotes, which your rich text right does not let you change.", value.Key);
        if (request.Mode == TextModes.Rephrase && RichTextRules.Plain(value.Current).Length == 0)
            return new AiIssue("nothing-to-rephrase", "There is no text to rephrase yet: use compose.", value.Key);
        if (request.Instruction is { Length: > ComposeRequest.MaxInstruction })
            return new AiIssue("instruction-too-long", $"Keep your instruction under {ComposeRequest.MaxInstruction} characters.");
        return null;
    }

    private async Task<IReadOnlyList<GroundingPassage>> PassagesAsync(ComposeRequest request, PostForAi post, ComposeValue value, string culture,
        CallerCredentials caller, CancellationToken ct)
    {
        var take = Math.Clamp(options.Value.GroundingPassages, 0, 5);
        if (take == 0) return [];
        try
        {
            var seed = RichTextRules.Plain(value.Current) is { Length: > 0 } current ? $"{post.Title} {current}" : post.Title;
            var found = await grounding.PassagesAsync(new GroundingQuery(request.PostId, seed, culture, take), caller, ct);
            var chars = Math.Clamp(options.Value.GroundingPassageChars, 100, 1000);
            return [.. found.Take(take).Select(p => p with { Text = Cap(p.Text, chars), Title = Cap(p.Title, 120) })];
        }
        catch (Exception e) when (e is ModuleUnavailableException or HttpRequestException or JsonException)
        {
            return []; // grounding is best effort: a writer is never stopped by Search being away
        }
    }

    private static string Cap(string text, int chars) => text.Length <= chars ? text : text[..chars].TrimEnd() + " …";

    private static int Length(string text, ComposeValue value) => value.RichText ? RichTextRules.Plain(text).Length : text.Length;

    public static string LevelName(RichLevel level) => level switch { RichLevel.Full => "full", RichLevel.Basic => "basic", _ => "none" };

    private static CapabilityOutcome Refused(string code, string message) => new([], [new AiIssue(code, message)]);
}
