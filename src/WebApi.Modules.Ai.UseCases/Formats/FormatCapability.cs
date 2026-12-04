using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.FormatAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Formats;

/// <summary>
/// The body of <c>POST /formats/create</c>: the post kind (its root field key, e.g. <c>post.news</c>), an optional name
/// for the format, an optional post to fit it to, the language of the reasons (<c>ar</c> or <c>en</c>) and an optional
/// device the format is mainly for (<c>mobile</c>, <c>tablet</c>, <c>desktop</c>).
/// </summary>
public sealed record FormatRequest(string PostKind, string? Name, int? PostId, string Culture, string? Device);

/// <summary>
/// Creates a new page format of a post kind (the <see cref="Capabilities.Format"/> capability, the Personalized
/// Formatter's "Create"):
/// <list type="number">
/// <item>reads the kind's root field from DynamicFields as the caller (values, kinds, schema.org roles, child rules),
/// the post's features from Content when a post is given (counts only), the tenant's page displays of the kind, and the
/// few-shot examples (<see cref="IFormatExamples"/>: best first);</item>
/// <item>asks the model for a display tree as structured output (<see cref="DisplayTreeSchema"/>, derived from the kind);</item>
/// <item>makes the safe fixes and checks the tree (<see cref="IDisplayChecker"/>: DynamicFields' dry run, else its rules, the SEO
/// roles as errors; and the post's body must be shown); when it fails, asks once more with the issues; when only roles
/// or the body are still missing after that, adds them (roles after the title, the body at the end);</item>
/// <item>returns a <c>display</c> suggestion (key <c>full-…</c>, title in English and Arabic, trees, reasons in the
/// post's language) and keeps the proposal (no text of the post) for Apply and for training.</item>
/// </list>
/// Nothing is saved in DynamicFields here: the editor applies the suggestion (<c>POST /formats/apply</c>), which saves a
/// display <b>draft</b> as them. Publishing stays with a person who has <c>dynamicfields.displays</c>.
/// </summary>
public sealed class FormatCapability(IKindReader kinds, IDisplayCatalog displays, IPostFeatureReader features, IFormatExamples examples,
    IDisplayChecker checker, IRepository<FormatProposal> proposals, TimeProvider clock) : IAiCapability
{
    public const int MaxExamples = 3;
    private const int MaxAttempts = 2;

    /// <summary>The title a tree is checked with in the model rounds (DynamicFields asks for one; the model's comes later).</summary>
    private static readonly IReadOnlyDictionary<string, string> CheckTitle = new Dictionary<string, string> { ["en"] = "New format", ["ar"] = "تنسيق جديد" };

    public string Key => Capabilities.Format;

    public ModelPriority Priority => ModelPriority.Structured;

    public async Task<CapabilityOutcome> RunAsync(CapabilityRun run, CancellationToken ct)
    {
        var request = run.Request.Deserialize<FormatRequest>(JsonSerializerOptions.Web)
                      ?? throw new CapabilityException("The request is empty.");
        var culture = string.IsNullOrWhiteSpace(request.Culture) ? "ar" : request.Culture.Trim().ToLowerInvariant();
        var device = string.IsNullOrWhiteSpace(request.Device) ? null : request.Device.Trim().ToLowerInvariant();

        var kind = await kinds.GetAsync(request.PostKind.Trim(), null, run.Caller, ct)
                   ?? throw new CapabilityException($"The post kind '{request.PostKind}' is not published in DynamicFields, or you may not see it.");
        PostFeatures? post = null;
        if (request.PostId is > 0 and var postId)
            post = await features.GetAsync(postId, culture, run.Caller, ct)
                   ?? throw new CapabilityException($"Post {postId} was not found, or you may not see it.");

        var existing = (await displays.ListAsync(kind.Key, run.Caller, ct)).Select(d => d.Key).ToList();
        var context = new FormatContext(kind, post, culture, device);
        var shown = await examples.FindAsync(context, MaxExamples, run.Caller, ct);

        var outcome = await CreateAsync(run, context, shown, existing.Where(DisplayModel.IsPageKey).ToList(), request.Name, ct, checker);
        if (outcome.Tree is null)
            return new CapabilityOutcome([], [new AiIssue("invalid", "The model's answer was not a display tree.")], Invalid: true);

        var key = DisplayModel.Unique(DisplayModel.FormatKey(request.Name) ?? DisplayModel.FormatKey(outcome.Name) ?? "full-ai", existing);
        var title = Title(outcome.Title, outcome.Name, key, request.Name, culture);
        var trees = new JsonObject { ["default"] = outcome.Tree.DeepClone() };
        var left = (await checker.CheckAsync(kind, key, title, trees, run.Caller, ct)).Where(i => !i.Warning).ToList();
        var valid = left.Count == 0;

        var patchId = Guid.NewGuid().ToString("N");
        await proposals.AddAsync(FormatProposal.Create(patchId, run.Job.Id, run.Job.UserId, kind.Key, kind.Version, key,
            JsonSerializer.Serialize(title), culture, device, request.PostId, post?.ToJson() ?? "{}", [.. shown.Select(e => e.Key)],
            run.Job.Route.ServedBy, valid, outcome.Repairs, trees.ToJsonString(), DisplayTreeCheck.CountAll(trees), clock.GetUtcNow()), ct);

        var patch = new SuggestionPatch(
            Id: patchId,
            Target: PatchTargets.Display,
            PostId: request.PostId ?? 0,
            BaseVersion: 0,
            Display: new DisplayPatch(kind.Key, kind.Version, key, title, JsonSerializer.SerializeToElement(trees), culture, outcome.Reasons, valid,
                [.. shown.Select(e => e.Key)], outcome.Fixes, device),
            Rationale: valid
                ? "A new page format, checked against the post kind; Apply saves it as a display draft (a person publishes it)."
                : "The format still fails the checks and cannot be applied.");
        var issues = left.Select(i => new AiIssue("invalid", i.Message, i.Path)).ToList();
        return new CapabilityOutcome([patch], issues, Invalid: !valid);
    }

    /// <summary>What the model rounds produced: the fixed tree (null: never a tree), its name, title, reasons, the fixes made and repairs used.</summary>
    public sealed record Created(JsonObject? Tree, string? Name, IReadOnlyDictionary<string, string> Title, IReadOnlyList<string> Reasons,
        IReadOnlyList<string> Fixes, int Repairs, bool PassedBeforeRoles);

    /// <summary>
    /// The model rounds: ask, fix, check; once more with the issues when it fails; roles added as a last resort. Public so
    /// the eval runs exactly this.
    /// </summary>
    public static async Task<Created> CreateAsync(CapabilityRun run, FormatContext context, IReadOnlyList<FormatExample> examples,
        IReadOnlyList<string> existingKeys, string? name, CancellationToken ct, IDisplayChecker? checker = null)
    {
        var kind = context.Kind;
        checker ??= LocalDisplayChecker.Instance;
        var messages = FormatPrompt.Build(context, examples, existingKeys, name).ToList();
        var chatOptions = new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonSerializer.SerializeToElement(DisplayTreeSchema.For(kind)), "page_format",
                "A page format of a news post kind: a display tree."),
            Temperature = 0.4f,
            MaxOutputTokens = 3072
        };
        // Checked as a format's key, so the page roles apply whatever name the model gives.
        const string checkKey = DisplayModel.FormatPrefix + "new";

        JsonObject? answer = null, tree = null;
        var fixes = new List<string>();
        var repairs = 0;
        var passed = false;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (attempt > 1) { run.Output.Append(Environment.NewLine); repairs++; }
            var text = await AskAsync(run, messages, chatOptions, ct);
            var parsed = FormatPrompt.Parse(text);
            if (parsed is null)
            {
                messages.Add(new ChatMessage(ChatRole.Assistant, text));
                messages.Add(FormatPrompt.Repair([new TreeIssue("/tree", "The answer was not one JSON object with a \"tree\".")]));
                continue;
            }
            answer = parsed;
            var (fixedTree, made) = DisplayTreeCheck.Normalize(kind, (JsonObject)parsed["tree"]!);
            tree = fixedTree;
            fixes = [.. made];
            var issues = (await checker.CheckAsync(kind, checkKey, CheckTitle, new JsonObject { ["default"] = tree.DeepClone() }, run.Caller, ct)).ToList();
            // Not a DynamicFields rule, but a page without the post's body is no page: the model gets it back too.
            if (kind.Children.Count > 0 && !DisplayTreeCheck.ShowsBody(tree))
                issues.Add(new TreeIssue("/tree", "The page must show the post's body: add one children node."));
            if (!issues.Any(i => !i.Warning)) { passed = true; break; }
            if (attempt < MaxAttempts)
            {
                messages.Add(new ChatMessage(ChatRole.Assistant, text));
                messages.Add(FormatPrompt.Repair(issues));
            }
        }

        if (tree is null) return new Created(null, null, new Dictionary<string, string>(), [], [], repairs, false);

        if (!passed)
        {
            var (withRoles, added) = DisplayTreeCheck.AddMissingRoles(kind, tree);
            if (added.Count > 0)
            {
                tree = withRoles;
                fixes.Add($"added what the page must show: {string.Join(", ", added)}");
            }
            var (withBody, bodyAdded) = DisplayTreeCheck.AddBody(kind, tree);
            if (bodyAdded)
            {
                tree = withBody;
                fixes.Add("added the post's body at the end");
            }
        }

        var title = new Dictionary<string, string>(StringComparer.Ordinal);
        if (answer?["title"] is JsonObject t)
            foreach (var lang in new[] { "en", "ar" })
                if (t[lang] is JsonValue v && v.TryGetValue<string>(out var s) && SeoPrompt.Clean(s) is { Length: > 0 } clean)
                    title[lang] = clean.Length > DisplayTreeSchema.TitleMaxLength ? clean[..DisplayTreeSchema.TitleMaxLength] : clean;
        var reasons = answer?["reasons"] is JsonArray r
            ? r.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? SeoPrompt.Clean(s) : "")
                .Where(s => s.Length > 0).Select(s => s.Length > DisplayTreeSchema.ReasonMaxLength ? s[..DisplayTreeSchema.ReasonMaxLength] : s)
                .Take(DisplayTreeSchema.MaxReasons).ToList()
            : [];
        var modelName = answer?["name"] is JsonValue nv && nv.TryGetValue<string>(out var n) ? n : null;
        return new Created(tree, modelName, title, reasons, fixes, repairs, passed);
    }

    /// <summary>
    /// The title per language: the model's, else the model's name (or the key) in words. The editor's own name, when given,
    /// is the title in the request's language.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Title(IReadOnlyDictionary<string, string> model, string? modelName, string key,
        string? editorName = null, string? culture = null)
    {
        static string Cut(string s) => s.Length > DisplayTreeSchema.TitleMaxLength ? s[..DisplayTreeSchema.TitleMaxLength] : s;
        var fallback = Cut(SeoPrompt.Clean(modelName?.Replace('-', ' ')) is { Length: > 0 } n ? n : key[DisplayModel.FormatPrefix.Length..].Replace('-', ' '));
        var title = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["en"] = model.GetValueOrDefault("en") ?? fallback,
            ["ar"] = model.GetValueOrDefault("ar") ?? fallback
        };
        if (SeoPrompt.Clean(editorName) is { Length: > 0 } own)
            title[culture is { Length: >= 2 } c && c.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "ar"] = Cut(own);
        return title;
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
}

/// <summary>POST /formats/create: start a format job (202 with the job id; the suggestion arrives with <c>ai.done</c>).</summary>
public sealed record StartFormatCommand(FormatRequest Request, CallerCredentials Caller) : ICommand<Result<JobStarted>>;

public sealed class StartFormatHandler(JobStarter starter) : ICommandHandler<StartFormatCommand, Result<JobStarted>>
{
    public static IReadOnlyList<string> Devices { get; } = ["mobile", "tablet", "desktop"];

    public async ValueTask<Result<JobStarted>> Handle(StartFormatCommand command, CancellationToken ct)
    {
        var r = command.Request;
        if (string.IsNullOrWhiteSpace(r.PostKind) || r.PostKind.Length > FormatProposal.KindLength)
            return Result<JobStarted>.Invalid(new ValidationError(nameof(FormatRequest.PostKind), "Name the post kind (its root field key, e.g. post.news)."));
        if (r.Culture is not ({ Length: 2 } or { Length: 5 }))
            return Result<JobStarted>.Invalid(new ValidationError(nameof(FormatRequest.Culture), "The culture is a language code such as 'ar' or 'en'."));
        if (r.Device is { } device && !Devices.Contains(device.Trim().ToLowerInvariant()))
            return Result<JobStarted>.Invalid(new ValidationError(nameof(FormatRequest.Device), "The device is mobile, tablet or desktop (AMP pages are never personalized)."));
        if (r.Name is { Length: > DisplayTreeSchema.TitleMaxLength })
            return Result<JobStarted>.Invalid(new ValidationError(nameof(FormatRequest.Name), $"A format's name has at most {DisplayTreeSchema.TitleMaxLength} characters."));
        if (r.PostId is <= 0)
            return Result<JobStarted>.Invalid(new ValidationError(nameof(FormatRequest.PostId), "A post id is a positive number; leave it out for none."));
        return await starter.StartAsync(Capabilities.Format, r, command.Caller, ct);
    }
}
