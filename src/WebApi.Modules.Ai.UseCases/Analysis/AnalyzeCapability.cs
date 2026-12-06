using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Analysis;

/// <summary>
/// The workspace analysis (A2), two modes:
/// <list type="bullet">
/// <item><b>explain</b>: the studio's problems and warnings of a view (the panel reads them through the studio handle; the AMP
/// checker's and DynamicFields' findings are among them) are explained, and each gets a fix when there is one: pinned token
/// changes (a <c>layout</c> fix, applied through the studio's handle) or a rewrite of the text value it is about (a <c>text</c>
/// fix, saved through Content like a compose). Problems and warnings stay apart in the answer.</item>
/// <item><b>style</b>: theme-token suggestions for the view or the selected part, as a <c>layout</c> patch.</item>
/// </list>
/// The model can only name a part of the saved view and a property and token the theme pins (the schema's enums, checked again
/// here); a change outside that is dropped. Nothing is applied by the assistant.
/// </summary>
public sealed class AnalyzeCapability(IPostReader posts, IDesignReader designs, IComposeValues values, IOptions<AiOptions> options) : IAiCapability
{
    private static readonly string[] Views = ["mobile", "tablet", "desktop", "amp"];

    public string Key => Capabilities.Analyze;

    public ModelPriority Priority => ModelPriority.Structured;

    public async Task<CapabilityOutcome> RunAsync(CapabilityRun run, CancellationToken ct)
    {
        var request = run.Request.Deserialize<AnalyzeRequest>(JsonSerializerOptions.Web)
                      ?? throw new CapabilityException("The request is empty.");
        var view = request.View?.Trim().ToLowerInvariant() ?? "";
        if (!Views.Contains(view)) return Refused("bad-view", "The view is mobile, tablet, desktop or amp.");
        if (!AnalyzeModes.IsKnown(request.Mode)) return Refused("bad-mode", "The mode is explain or style.");
        var culture = string.IsNullOrWhiteSpace(request.Culture) ? "ar" : request.Culture.Trim().ToLowerInvariant();
        request = request with { View = view, Culture = culture };

        var post = await posts.GetAsync(request.PostId, run.Caller, ct)
                   ?? throw new CapabilityException($"Post {request.PostId} was not found, or you may not see it.");
        var design = await designs.ReadAsync(request.PostId, view, run.Caller, ct);

        return request.Mode == AnalyzeModes.Style
            ? await StyleAsync(request, post, design, run, ct)
            : await ExplainAsync(request, post, design, run, ct);
    }

    private async Task<CapabilityOutcome> StyleAsync(AnalyzeRequest request, PostForAi post, DesignViewForAi? design, CapabilityRun run, CancellationToken ct)
    {
        if (design is not { Parts.Count: > 0 })
            return Refused("no-design", "The post has no saved design for this view yet, so there is nothing to style: save the design first.");
        var parts = Within(design, request.Selection);
        if (parts.Count == 0) return Refused("no-part", "The selected part is not in the saved design of this view.");

        var answer = await AskAsync(run, AnalyzePrompt.Style(request, post, design with { Parts = [.. design.Parts.Where(p => parts.Contains(p.Id))] }),
            AnalyzePrompt.StyleSchema([.. parts]), "style_suggestion", ct);
        if (answer is not { } root) return new CapabilityOutcome([], [new AiIssue("bad-answer", "The model's answer was not usable; try again.")], Invalid: true);

        var (ops, dropped) = AnalyzePrompt.ValidOps(root.TryGetProperty("ops", out var o) ? o : default, parts);
        var issues = new List<AiIssue>();
        if (dropped > 0) issues.Add(new AiIssue("dropped", $"{dropped} change(s) named a part or a token the theme does not have, and were left out."));
        if (ops.Count == 0)
            return new CapabilityOutcome([], [.. issues, new AiIssue("nothing", "The model found nothing to change in this view's style.")]);

        var rationale = root.TryGetProperty("rationale", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        var patch = new SuggestionPatch(Guid.NewGuid().ToString("N"), PatchTargets.Layout, post.Id, post.Version,
            Layout: new LayoutPatch(request.View, ops), Rationale: rationale);
        return new CapabilityOutcome([patch], issues);
    }

    private async Task<CapabilityOutcome> ExplainAsync(AnalyzeRequest request, PostForAi post, DesignViewForAi? design, CapabilityRun run, CancellationToken ct)
    {
        var problems = (request.Problems ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p.Message))
            .Select(p => p with
            {
                Message = Cap(p.Message, AnalyzeRequest.MaxMessage),
                Code = Cap(p.Code ?? "", 60),
                Severity = string.Equals(p.Severity, "warning", StringComparison.OrdinalIgnoreCase) ? "warning" : "problem",
                PartId = p.PartId is { Length: > 0 and <= 80 } part ? part : null,
                Path = p.Path is { Length: > 0 and <= 120 } path ? path : null
            })
            // Problems first, then warnings: the model's limit cuts the warnings, never a problem.
            .OrderBy(p => p.Severity == "problem" ? 0 : 1)
            .Take(AnalyzeRequest.MaxProblems)
            .ToList();
        if (problems.Count == 0)
            return Refused("no-findings", "The studio reports no problems or warnings in this view.");

        var texts = await TextCandidatesAsync(request, problems, run.Caller, ct);
        var parts = design?.Parts.Select(p => p.Id).ToList() ?? [];
        var answer = await AskAsync(run, AnalyzePrompt.Explain(request, post, problems, design, texts),
            AnalyzePrompt.ExplainSchema(problems.Count, parts), "analysis", ct);
        if (answer is not { } root) return new CapabilityOutcome([], [new AiIssue("bad-answer", "The model's answer was not usable; try again.")], Invalid: true);

        var byIndex = new Dictionary<int, JsonElement>();
        if (root.TryGetProperty("findings", out var findings) && findings.ValueKind == JsonValueKind.Array)
            foreach (var f in findings.EnumerateArray())
                if (f.ValueKind == JsonValueKind.Object && f.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) && n >= 0 && n < problems.Count)
                    byIndex[n] = f;

        var result = new List<AnalysisFinding>();
        var dropped = 0;
        for (var i = 0; i < problems.Count; i++)
        {
            var p = problems[i];
            AnalysisFinding finding = new(p.Severity, p.Code, p.Message, p.PartId, p.Path, null, null);
            if (byIndex.TryGetValue(i, out var f))
            {
                var explanation = Str(f, "explanation");
                var (fix, lost) = Fix(request, f, parts, texts.FirstOrDefault(t => t.Index == i));
                dropped += lost;
                finding = finding with { Explanation = explanation, Fix = fix };
            }
            result.Add(finding);
        }

        var issues = new List<AiIssue>();
        if (dropped > 0) issues.Add(new AiIssue("dropped", $"{dropped} fix(es) named a part, a token or a text the theme or the field does not allow, and were left out."));
        var patch = new SuggestionPatch(Guid.NewGuid().ToString("N"), PatchTargets.Analysis, post.Id, post.Version,
            Analysis: new AnalysisPatch(request.View, request.Culture, result));
        return new CapabilityOutcome([patch], issues);
    }

    private static (FindingFix? Fix, int Dropped) Fix(AnalyzeRequest request, JsonElement finding, IReadOnlyCollection<string> parts, TextCandidate? text)
    {
        switch (Str(finding, "fix"))
        {
            case "layout":
            {
                var (ops, dropped) = AnalyzePrompt.ValidOps(finding.TryGetProperty("ops", out var o) ? o : default, parts);
                return ops.Count == 0 ? (null, dropped) : (new FindingFix(FindingFix.KindLayout, new LayoutPatch(request.View, ops)), dropped);
            }
            case "text":
            {
                if (text is null || Str(finding, "text") is not { Length: > 0 } written) return (null, 1);
                var value = text.Value;
                if (ComposeCapability.Check(new ComposeRequest(value.PostId, value.Part, value.Key, TextModes.Rephrase, request.Culture), value) is not null)
                    return (null, 1); // the caller may not write this value (rich text rights), so no fix is offered for it
                var cleaned = ComposePrompt.Finish(written, value);
                var length = value.RichText ? RichTextRules.Plain(cleaned).Length : cleaned.Length;
                if (length == 0 || (value.MaxLength is { } max && length > max)) return (null, 1);
                return (new FindingFix(FindingFix.KindText, Text: new TextPatch(value.Part, value.Key, value.Label, TextPatch.Modes.Rephrase, request.Culture,
                    value.RichText, ComposeCapability.LevelName(value.Level), cleaned, value.Current, value.MaxLength)), 0);
            }
            case "advice":
                return Str(finding, "advice") is { Length: > 0 } advice ? (new FindingFix(FindingFix.KindAdvice, Advice: advice), 0) : (null, 0);
            default:
                return (null, 0);
        }
    }

    /// <summary>
    /// The text value each finding is about, when it has one: its part (<c>prop:{key}</c> or <c>content:{id}</c>) and, for a content,
    /// the value its path ends in (else its only text value). Read as the caller, a few at most.
    /// </summary>
    private async Task<IReadOnlyList<TextCandidate>> TextCandidatesAsync(AnalyzeRequest request, IReadOnlyList<AnalysisProblem> problems,
        CallerCredentials caller, CancellationToken ct)
    {
        var found = new List<TextCandidate>();
        for (var i = 0; i < problems.Count && found.Count < 6; i++)
        {
            var p = problems[i];
            if (p.PartId is not { } part || !(part.StartsWith("prop:", StringComparison.Ordinal) || part.StartsWith("content:", StringComparison.Ordinal))) continue;
            try
            {
                var read = await values.ReadAsync(request.PostId, part, KeyOf(p), caller, ct);
                if (read.Values.Count == 1) found.Add(new TextCandidate(i, read.Values[0]));
                else if (read.Values.Count > 1 && KeyOf(p) is null) continue; // more than one value and the finding does not say which
            }
            catch (ModuleUnavailableException)
            {
                // Without Content there is no text fix; the explanation still stands.
            }
        }
        return found;
    }

    /// <summary>The value key a path points at: <c>/content/text</c> or <c>/text</c> → <c>text</c>; null when it says nothing.</summary>
    public static string? KeyOf(AnalysisProblem problem)
    {
        if (problem.PartId?.StartsWith("prop:", StringComparison.Ordinal) == true) return problem.PartId["prop:".Length..];
        if (problem.Path is not { Length: > 0 } path) return null;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length == 0 || segments[^1] is "content" or "style" ? null : segments[^1];
    }

    /// <summary>The ids of the part (or region) and everything inside it, or every part of the view with no selection.</summary>
    public static IReadOnlySet<string> Within(DesignViewForAi view, string? selection)
    {
        var all = view.Parts.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        if (selection is null) return all;
        if (!all.Contains(selection)) return new HashSet<string>();
        var inside = new HashSet<string>(StringComparer.Ordinal) { selection };
        var grew = true;
        while (grew)
        {
            grew = false;
            foreach (var part in view.Parts)
                if (part.Region is { } region && inside.Contains("region:" + region) && inside.Add(part.Id)) grew = true;
        }
        return inside;
    }

    private async Task<JsonElement?> AskAsync(CapabilityRun run, IReadOnlyList<ChatMessage> messages, JsonElement schema, string name, CancellationToken ct)
    {
        var chatOptions = new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, name, "The studio analysis."),
            Temperature = 0.2f,
            MaxOutputTokens = 2048
        };
        var text = new StringBuilder();
        var think = new ThinkFilter();
        await foreach (var update in run.Chat.GetStreamingResponseAsync(messages, chatOptions, ct))
        {
            if (update.Text is { Length: > 0 } piece && think.Push(piece) is { Length: > 0 } shown)
            {
                text.Append(shown);
                run.Output.Append(shown);
            }

            foreach (var usage in update.Contents.OfType<UsageContent>()) run.Usage.Add(usage.Details);
        }
        text.Append(think.Flush());
        return Parse(text.ToString());
    }

    /// <summary>The answer as a JSON object (code fences tolerated); null when it is not one.</summary>
    public static JsonElement? Parse(string answer)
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
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;

    private static string Cap(string text, int chars) => text.Length <= chars ? text : text[..chars];

    private static CapabilityOutcome Refused(string code, string message) => new([], [new AiIssue(code, message)]);
}

/// <summary>POST /analyze: start an analysis job for one view (202 with the job id).</summary>
public sealed record StartAnalyzeCommand(AnalyzeRequest Request, CallerCredentials Caller) : ICommand<Result<JobStarted>>;

public sealed class StartAnalyzeHandler(JobStarter starter) : ICommandHandler<StartAnalyzeCommand, Result<JobStarted>>
{
    public async ValueTask<Result<JobStarted>> Handle(StartAnalyzeCommand command, CancellationToken ct)
    {
        var r = command.Request;
        if (r.PostId <= 0) return Invalid(nameof(r.PostId), "Name the post.");
        if (!AnalyzeModes.IsKnown(r.Mode)) return Invalid(nameof(r.Mode), "The mode is explain or style.");
        if (r.View is not ("mobile" or "tablet" or "desktop" or "amp")) return Invalid(nameof(r.View), "The view is mobile, tablet, desktop or amp.");
        if (r.Culture is not ({ Length: 2 } or { Length: 5 })) return Invalid(nameof(r.Culture), "The culture is a language code such as 'ar' or 'en'.");
        return await starter.StartAsync(Capabilities.Analyze, r, command.Caller, ct);
    }

    private static Result<JobStarted> Invalid(string field, string message) => Result<JobStarted>.Invalid(new ValidationError(field, message));
}
