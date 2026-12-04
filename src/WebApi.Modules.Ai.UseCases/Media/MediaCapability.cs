using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Media;

/// <summary>
/// The body of <c>POST /media/describe</c>: the file (a Storage file id), the editor's language (<c>ar</c> or <c>en</c>:
/// the keyword names are in it) and, when the file is being picked for a post, that post (its title is context).
/// </summary>
public sealed record MediaRequest(Guid FileId, string Culture, int? PostId = null);

/// <summary>
/// Proposes the texts and keywords of one file in Module.Media ("Suggest with AI" in its Describe dialog):
/// <list type="number">
/// <item>reads the file from Media (and its folders from Storage) as the caller, who must be allowed to describe it, and
/// the post's title from Content when a post is named (optional: a post the caller cannot read is left out);</item>
/// <item>asks the model for the description, alt text and caption in Arabic and English and keyword names in the
/// editor's language, as structured output: a field with text in the other language only is translated, a field empty in
/// both is drafted from what the data says, or left empty;</item>
/// <item>returns a <c>media</c> patch with the proposals for the fields that are empty now (a text the editor wrote is
/// never proposed again), and a <c>keywords</c> patch of the names, each with the concepts Keywords matched to it
/// (<c>POST /api/keywords/concepts/match</c>, as the caller), leaving out the names whose concept the file already has.</item>
/// </list>
/// Nothing is written: the editor uses the proposals in the Describe dialog and saves through Media.
/// </summary>
public sealed class MediaCapability(IMediaReader media, IPostReader posts, IKeywordMatcher keywords, IOptions<AiOptions> options) : IAiCapability
{
    private const int MaxAttempts = 2;

    public string Key => Capabilities.Media;

    public ModelPriority Priority => ModelPriority.Structured;

    public async Task<CapabilityOutcome> RunAsync(CapabilityRun run, CancellationToken ct)
    {
        var request = run.Request.Deserialize<MediaRequest>(JsonSerializerOptions.Web)
                      ?? throw new CapabilityException("The request is empty.");
        var culture = Culture(request.Culture);

        var file = await media.GetAsync(request.FileId, run.Caller, ct)
                   ?? throw new CapabilityException("The file was not found, or you may not see it.");
        if (!file.CanEdit) throw new CapabilityException("You may not describe this file.");

        var postTitle = await PostTitleAsync(request.PostId, run.Caller, ct);
        var messages = MediaPrompt.Build(file, postTitle, culture, options.Value.MaxContextChars).ToList();
        var chatOptions = new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonSerializer.SerializeToElement(MediaPrompt.Schema()), "media_texts",
                "The texts and keywords of a file in a news organization's media library."),
            Temperature = 0.2f,
            MaxOutputTokens = 1536
        };

        Answer? answer = null;
        for (var attempt = 1; attempt <= MaxAttempts && answer is null; attempt++)
        {
            if (attempt > 1) run.Output.Append(Environment.NewLine);
            var text = await AskAsync(run, messages, chatOptions, ct);
            answer = Parse(text);
            if (answer is not null) break;
            messages.Add(new ChatMessage(ChatRole.Assistant, text));
            messages.Add(MediaPrompt.Repair());
        }

        if (answer is null)
            return new CapabilityOutcome([], [new AiIssue("invalid", "The model's answer was not the file's texts.")], Invalid: true);

        var patches = new List<SuggestionPatch>();
        var fields = Proposals(file, answer);
        if (fields.Count > 0)
            patches.Add(new SuggestionPatch(
                Id: Guid.NewGuid().ToString("N"),
                Target: PatchTargets.Media,
                PostId: request.PostId ?? 0,
                BaseVersion: file.Version,
                Media: new MediaPatch(file.FileId, culture, fields),
                Rationale: fields.Any(f => f.Basis == MediaFieldProposal.Draft)
                    ? "Drafts are written from the file's name, folders and post: check them before saving."
                    : null));

        if (answer.Keywords.Count > 0)
        {
            IReadOnlyList<KeywordCandidate> candidates = [.. answer.Keywords.Select(l => new KeywordCandidate(l, culture))];
            var matches = KeywordMatching.Request(candidates, culture) is { } match
                ? await keywords.MatchAsync(match, run.Caller, ct)
                : null;
            var keywordsPatch = WithoutKept(KeywordMatching.Apply(candidates, [], matches), file);
            if (keywordsPatch.Candidates.Count > 0)
                patches.Add(new SuggestionPatch(
                    Id: Guid.NewGuid().ToString("N"),
                    Target: PatchTargets.Keywords,
                    PostId: request.PostId ?? 0,
                    BaseVersion: file.Version,
                    Keywords: keywordsPatch,
                    Rationale: keywordsPatch.Matched
                        ? "Names, with the concepts Keywords found for them; the editor chooses the concepts."
                        : "Names to look for with the Keywords picker; the editor chooses the concepts."));
        }

        return patches.Count > 0
            ? new CapabilityOutcome(patches, [])
            : new CapabilityOutcome([], [new AiIssue("nothing", "Nothing to suggest: the texts are written, and the file's name, folders and post say nothing more.")]);
    }

    /// <summary>The post's title, or null (no post, or one the caller cannot read, or Content unavailable: context only).</summary>
    private async Task<string?> PostTitleAsync(int? postId, CallerCredentials caller, CancellationToken ct)
    {
        if (postId is not > 0) return null;
        try
        {
            return (await posts.GetAsync(postId.Value, caller, ct))?.Title;
        }
        catch (ModuleUnavailableException)
        {
            return null;
        }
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

    /// <summary><c>ar</c> or <c>en</c>: the language of the keyword names.</summary>
    public static string Culture(string? culture) =>
        culture is { } c && c.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "ar";

    /// <summary>The model's answer: each language's fields (trimmed, cut to Media's lengths) and the keyword names.</summary>
    public sealed record Answer(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Texts, IReadOnlyList<string> Keywords)
    {
        public string Text(string language, string field) =>
            Texts.TryGetValue(language, out var fields) && fields.TryGetValue(field, out var value) ? value : "";
    }

    /// <summary>The answer, or null when it is not an object with both languages (code fences are tolerated).</summary>
    public static Answer? Parse(string answer)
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
            var texts = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var language in MediaPrompt.Languages)
            {
                if (parsed[language] is not JsonObject values) return null;
                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, max) in MediaPrompt.Fields)
                {
                    var value = values[key] is JsonValue v && v.TryGetValue<string>(out var s) ? SeoPrompt.Clean(s) : "";
                    fields[key] = value.Length <= max ? value : value[..max].TrimEnd();
                }
                texts[language] = fields;
            }

            var names = parsed[MediaPrompt.Keywords] is JsonArray list
                ? list.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? SeoPrompt.Clean(s) : "")
                    .Where(s => s.Length is > 0 and <= 120)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(MediaPrompt.MaxKeywords)
                    .ToList()
                : [];
            return new Answer(texts, names);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The proposals for the fields that are empty now, in both languages: a translation when the other language has the
    /// field, else a draft. A text the editor wrote is never proposed again, whatever the model answered.
    /// </summary>
    public static IReadOnlyList<MediaFieldProposal> Proposals(MediaForAi file, Answer answer)
    {
        var proposals = new List<MediaFieldProposal>();
        foreach (var language in MediaPrompt.Languages)
        {
            var other = MediaPrompt.Languages.First(l => l != language);
            foreach (var (key, _) in MediaPrompt.Fields)
            {
                if (!string.IsNullOrWhiteSpace(Field(file.TextIn(language), key))) continue;
                var value = answer.Text(language, key);
                if (value.Length == 0) continue;
                var basis = string.IsNullOrWhiteSpace(Field(file.TextIn(other), key)) ? MediaFieldProposal.Draft : MediaFieldProposal.Translation;
                proposals.Add(new MediaFieldProposal(key, language, value, basis));
            }
        }
        return proposals;
    }

    /// <summary>The candidates without those whose exact concept the file already has.</summary>
    public static KeywordsPatch WithoutKept(KeywordsPatch patch, MediaForAi file)
    {
        var kept = file.Keywords.Select(k => k.ConceptId).ToHashSet();
        var names = file.Keywords.SelectMany(k => new[] { k.NameAr, k.NameEn }).OfType<string>()
            .Select(n => n.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return patch with
        {
            Candidates = [.. patch.Candidates.Where(c =>
                !names.Contains(c.Label.Trim())
                && !(c.Exact && c.Matches is { Count: > 0 } m && kept.Contains(m[0].Id)))]
        };
    }

    private static string? Field(MediaTextForAi? text, string key) => key switch
    {
        MediaPrompt.Description => text?.Description,
        MediaPrompt.AltText => text?.AltText,
        MediaPrompt.Caption => text?.Caption,
        _ => null
    };
}

/// <summary>POST /media/describe: start proposing a file's texts and keywords (202 with the job id).</summary>
public sealed record StartMediaCommand(MediaRequest Request, CallerCredentials Caller) : ICommand<Result<JobStarted>>;

public sealed class StartMediaHandler(JobStarter starter) : ICommandHandler<StartMediaCommand, Result<JobStarted>>
{
    public async ValueTask<Result<JobStarted>> Handle(StartMediaCommand command, CancellationToken ct)
    {
        if (command.Request.FileId == Guid.Empty)
            return Result<JobStarted>.Invalid(new ValidationError(nameof(MediaRequest.FileId), "Name the file."));
        if (command.Request.Culture is not ({ Length: 2 } or { Length: 5 }))
            return Result<JobStarted>.Invalid(new ValidationError(nameof(MediaRequest.Culture), "The culture is a language code such as 'ar' or 'en'."));
        if (command.Request.PostId is <= 0)
            return Result<JobStarted>.Invalid(new ValidationError(nameof(MediaRequest.PostId), "The post id is positive, or left out."));
        return await starter.StartAsync(Capabilities.Media, command.Request, command.Caller, ct);
    }
}

/// <summary>GET /media/availability: whether "Suggest with AI" can describe files for the caller now. Asks no model.</summary>
public sealed record GetMediaAvailabilityQuery : IQuery<Result<KeywordAvailability>>;

public sealed class GetMediaAvailabilityHandler(AiRouter router, IAccessScopes access)
    : IQueryHandler<GetMediaAvailabilityQuery, Result<KeywordAvailability>>
{
    public ValueTask<Result<KeywordAvailability>> Handle(GetMediaAvailabilityQuery query, CancellationToken ct) =>
        new(KeywordAvailability.CheckAsync(router, access, Capabilities.Media, ct));
}
