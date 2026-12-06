using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Keywords;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;

/// <summary>
/// The body of a <c>keywords</c> job: the post, the language the names are wanted in, the concepts it already carries or
/// the editor dismissed (left out), and the most suggestions wanted.
/// </summary>
public sealed record ConceptsRequest(int PostId, string Culture, IReadOnlyList<string> Chosen, IReadOnlyList<string> Dismissed, int Take,
    bool Related = true);

/// <summary>
/// Proposes the concepts a post should carry (the <see cref="Capabilities.Keywords"/> capability), for Module.Seo's
/// keyword suggestions ("Suggest with AI"):
/// <list type="number">
/// <item>reads the post from Content as the caller: its own text and the text of every translation it has;</item>
/// <item>asks the model, as structured output, for the people, places, organizations, events and topics the post is
/// about, each with its schema.org type, the value it fits (<c>about</c>, <c>mentions</c>, <c>keywords</c>), a reason
/// and a score, named in the language asked;</item>
/// <item>looks the names up in Keywords (<c>POST /api/keywords/concepts/match</c>, as the caller): a name Keywords has a
/// concept of that very name for becomes that concept; any other name stays a new name, with the concepts like it, for
/// Keywords' create-concept dialog.</item>
/// <item>(A3) the published posts nearest the post by meaning (Search) vote with the concepts they carry
/// (<see cref="IRelatedConcepts"/>): a concept the model named and the similar posts carry too ranks higher; a name with
/// no concept of that very name but a like concept the similar posts carry becomes that existing concept; a concept the
/// model missed but most similar posts carry is offered below the model's picks. Without Search the votes are simply
/// absent and the answer is the model's alone.</item>
/// </list>
/// Nothing is written. The model's answer is never trusted for ids: it only gives names. The votes only rank, confirm and
/// offer concepts that exist; creating a concept is always the editor's, in Keywords' create-concept dialog.
/// </summary>
public sealed class KeywordsCapability(IPostReader posts, IKeywordMatcher keywords, IOptions<AiOptions> options,
    IRelatedConcepts? related = null) : IAiCapability
{
    /// <summary>The most concepts one answer may hold (the contract's <c>MaxTake</c> is larger; a model gives fewer good ones).</summary>
    public const int MaxConcepts = 20;

    public const int MaxNameLength = 80;
    public const int MaxReasonLength = 160;

    /// <summary>The schema.org types the model may give; anything else is <c>Thing</c>.</summary>
    public static IReadOnlyList<string> Types { get; } = ["Person", "Place", "Organization", "Event", "CreativeWork", "Product", "Thing"];

    public static IReadOnlyList<string> Fits { get; } = ["about", "mentions", "keywords"];

    public string Key => Capabilities.Keywords;

    public ModelPriority Priority => ModelPriority.Structured;

    public async Task<CapabilityOutcome> RunAsync(CapabilityRun run, CancellationToken ct)
    {
        var request = run.Request.Deserialize<ConceptsRequest>(JsonSerializerOptions.Web)
                      ?? throw new CapabilityException("The request is empty.");
        var culture = string.IsNullOrWhiteSpace(request.Culture) ? "ar" : request.Culture.Trim().ToLowerInvariant();
        var take = Math.Clamp(request.Take, 1, MaxConcepts);

        var post = await posts.GetAsync(request.PostId, run.Caller, ct)
                   ?? throw new CapabilityException($"Post {request.PostId} was not found, or you may not see it.");

        // The similar posts do not depend on the model: ask Search while the model works (Search is another pool and
        // embeds on its own, so this does not take the GPU gate's place).
        var votesTask = request.Related && related is not null
            ? related.VotesAsync(post, culture, run.Caller, ct)
            : Task.FromResult(RelatedVotes.None);

        var messages = ConceptsPrompt.Build(post, culture, take, options.Value.MaxContextChars).ToList();
        var chatOptions = new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonSerializer.SerializeToElement(Schema(take)), "post_concepts",
                "The concepts a news post is about."),
            Temperature = 0.2f,
            MaxOutputTokens = 1536
        };

        IReadOnlyList<Proposed>? proposed = null;
        for (var attempt = 1; attempt <= 2 && proposed is null; attempt++)
        {
            if (attempt > 1) run.Output.Append(Environment.NewLine);
            var text = await AskAsync(run, messages, chatOptions, ct);
            proposed = Parse(text);
            if (proposed is null)
            {
                messages.Add(new ChatMessage(ChatRole.Assistant, text));
                messages.Add(new ChatMessage(ChatRole.User,
                    "That was not one JSON object with a \"concepts\" list. Answer again with one JSON object that matches the schema, and nothing else."));
            }
        }

        if (proposed is null)
            return new CapabilityOutcome([], [new AiIssue("invalid", "The model's answer was not a list of concepts.")], Invalid: true);

        var kept = proposed.Take(take).ToList();
        var answer = kept.Count == 0
            ? null
            : await keywords.MatchAsync(new ConceptMatchRequest([.. kept.Select(p => p.Name)], culture), run.Caller, ct);
        var votes = await votesTask;
        var suggestions = Match(kept, answer, request.Chosen, request.Dismissed, votes, take);

        var patch = new SuggestionPatch(
            Id: Guid.NewGuid().ToString("N"),
            Target: PatchTargets.Concepts,
            PostId: post.Id,
            BaseVersion: post.Version,
            Concepts: new ConceptsPatch(culture, suggestions, Matched: answer is not null, RelatedPosts: votes.PostsRead),
            Rationale: answer is null
                ? "Keywords could not be asked: every name is new until the editor finds or creates its concept."
                : votes.PostsRead > 0
                    ? $"Names Keywords has a concept of are that concept, ranked by the {votes.PostsRead} most similar published posts; the others are new names to create."
                    : "Names Keywords has a concept of are that concept; the others are new names to create.");
        return new CapabilityOutcome([patch], []);
    }

    /// <summary>One concept as the model gave it (cleaned).</summary>
    public sealed record Proposed(string Name, string Type, string Fit, string? Reason, double Score);

    /// <summary>
    /// The answer's concepts, cleaned: names trimmed and cut, one per name (ignoring case), a known type and fit, a
    /// score from 0 to 1 (0.5 when missing), best first. Null when the answer is not a JSON object with a
    /// <c>concepts</c> list (code fences are tolerated).
    /// </summary>
    public static IReadOnlyList<Proposed>? Parse(string answer)
    {
        if (SeoCapability.Parse(answer, ["concepts"]) is not { } parsed
            || !parsed.TryGetPropertyValue("concepts", out var node) || node is not JsonArray items) return null;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(Proposed Concept, int Order)>();
        foreach (var item in items.OfType<JsonObject>())
        {
            var name = SeoPrompt.Clean(Text(item, "name"));
            if (name.Length == 0) continue;
            if (name.Length > MaxNameLength) name = name[..MaxNameLength].TrimEnd();
            if (!seen.Add(name)) continue;

            var type = Types.FirstOrDefault(t => string.Equals(t, Text(item, "type")?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "Thing";
            var fit = Fits.FirstOrDefault(f => string.Equals(f, Text(item, "fit")?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "keywords";
            var reason = SeoPrompt.Clean(Text(item, "reason"));
            if (reason.Length > MaxReasonLength) reason = reason[..MaxReasonLength].TrimEnd() + "…";
            var score = item.TryGetPropertyValue("score", out var s) && s is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d)
                ? Math.Clamp(d, 0, 1)
                : 0.5;
            result.Add((new Proposed(name, type, fit, reason.Length == 0 ? null : reason, score), result.Count));
        }

        return [.. result.OrderByDescending(r => r.Concept.Score).ThenBy(r => r.Order).Select(r => r.Concept)];
    }

    /// <summary>The nearest like concept a vote may turn a new name into must score at least this with Keywords (a whole-word match).</summary>
    public const double MinNearScore = 0.7;

    /// <summary>The best score a like concept (not the very name) gets.</summary>
    public const double MaxLikeScore = 0.7;

    /// <summary>
    /// The proposed names with Keywords' answer and the similar posts' votes:
    /// <list type="bullet">
    /// <item>a name with an exact match is that concept (named as Keywords names it); its score blends the model's with the
    /// share of the similar posts that carry it (<see cref="KeywordVoting.Blend"/>), so what the posts confirm ranks higher;</item>
    /// <item>any other name stays a new name with the concepts like it (at most five, the voted ones first), unless a like
    /// concept scores at least <see cref="MinNearScore"/> with Keywords and enough similar posts carry it
    /// (<see cref="KeywordVoting.Confirms"/>): the name then is that existing concept;</item>
    /// <item>a concept most similar posts carry that no name led to is offered after the model's picks (at most a fifth of
    /// <paramref name="take"/>), scored below them;</item>
    /// <item>a concept the post carries or the editor dismissed is left out, and so is a second suggestion of the same
    /// concept, or of a new name that reads like one already suggested (<see cref="KeywordVoting.Fold"/>).</item>
    /// </list>
    /// <paramref name="answer"/> null (Keywords not asked or not there): every name is new and there are no votes.
    /// </summary>
    public static IReadOnlyList<ConceptSuggestion> Match(IReadOnlyList<Proposed> proposed, IReadOnlyList<TermMatch>? answer,
        IReadOnlyList<string>? chosen, IReadOnlyList<string>? dismissed, RelatedVotes? votes = null, int take = MaxConcepts)
    {
        var byTerm = new Dictionary<string, TermMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in answer ?? [])
            if (!string.IsNullOrWhiteSpace(match.Term)) byTerm.TryAdd(match.Term.Trim(), match);
        var skip = new HashSet<string>((chosen ?? []).Concat(dismissed ?? []), StringComparer.Ordinal);
        var votesKnown = answer is not null && votes is { PostsRead: > 0 };
        var voteById = votesKnown ? votes!.Votes.ToDictionary(v => v.ConceptId) : [];

        var result = new List<ConceptSuggestion>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        static string Id(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        bool Taken(string id) => skip.Contains(id) || seenIds.Contains(id);

        // The concepts that take a name's place come first, so a later name that is only another way to say them is a duplicate.
        var planned = new List<(Proposed P, ConceptMatch? Concept, bool Exact, List<ConceptMatch> Near)>();
        foreach (var p in proposed)
        {
            var matches = byTerm.TryGetValue(p.Name, out var m)
                ? (m.Matches ?? []).Where(x => x.Id > 0).OrderByDescending(x => x.Score).Take(5).ToList()
                : [];
            if (m is { Exact: true } && matches.Count > 0) { planned.Add((p, matches[0], true, matches)); continue; }

            // A like concept the similar posts confirm stands for the name; the voted ones lead the list of like concepts.
            var voted = matches.Where(x => voteById.TryGetValue(x.Id, out var v) && x.Score >= MinNearScore && KeywordVoting.Confirms(v))
                .OrderByDescending(x => voteById[x.Id].Share).ThenByDescending(x => x.Score).ToList();
            var ordered = matches.OrderByDescending(x => voteById.ContainsKey(x.Id)).ThenByDescending(x => x.Score).ToList();
            planned.Add((p, voted.Count > 0 ? voted[0] : null, false, ordered));
        }

        foreach (var (p, concept, exact, near) in planned)
        {
            if (concept is not null)
            {
                var id = Id(concept.Id);
                if (Taken(id)) continue;
                seenIds.Add(id);
                seenNames.Add(KeywordVoting.Fold(concept.Name is { Length: > 0 } cn ? cn : p.Name));
                voteById.TryGetValue(concept.Id, out var vote);
                var score = KeywordVoting.Blend(p.Score, vote, votesKnown);
                if (!exact) score = Math.Min(score, MaxLikeScore); // a like concept is never as strong as the very name
                result.Add(new ConceptSuggestion(concept.Name is { Length: > 0 } n ? n : p.Name, id, concept.Type ?? p.Type, p.Fit, score, p.Reason,
                    Votes: vote?.Posts ?? 0, Basis: vote is not null ? SuggestionBases.NameAndVotes : SuggestionBases.Name));
                continue;
            }

            var key = KeywordVoting.Fold(p.Name);
            if (key.Length == 0 || !seenNames.Add(key)) continue;
            result.Add(new ConceptSuggestion(p.Name, null, p.Type, p.Fit, p.Score, p.Reason, near.Count > 0 ? near : null, Basis: SuggestionBases.New));
        }

        // Best first: the votes may have moved a name up or down.
        result = [.. result.Select((r, i) => (r, i)).OrderByDescending(x => x.r.Score).ThenBy(x => x.i).Select(x => x.r)];

        // Concepts the similar posts agree on, that no name led to: after the model's picks, never above them.
        if (votesKnown)
        {
            var room = Math.Max(1, take / 5);
            foreach (var vote in votes!.Votes.Where(v => KeywordVoting.Offerable(v, votes.PostsRead)).Where(v => v.Concept is not null))
            {
                if (room == 0) break;
                var id = Id(vote.ConceptId);
                var name = vote.Concept!.Name;
                if (Taken(id) || seenNames.Contains(KeywordVoting.Fold(name))) continue;
                seenIds.Add(id);
                seenNames.Add(KeywordVoting.Fold(name));
                room--;
                result.Add(new ConceptSuggestion(name, id, vote.Concept.Type, KeywordFits.Keywords,
                    Math.Round(Math.Min(KeywordVoting.MaxVotedOnlyScore, vote.Share), 4), null, Votes: vote.Posts, Basis: SuggestionBases.Votes));
            }
        }

        return result;
    }

    /// <summary>The JSON Schema of the answer: <c>{ concepts: [{ name, type, fit, reason, score }] }</c>.</summary>
    public static JsonObject Schema(int take) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["concepts"] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = take,
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["name"] = new JsonObject { ["type"] = "string", ["maxLength"] = MaxNameLength },
                        ["type"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Types.Select(t => (JsonNode)t)]) },
                        ["fit"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Fits.Select(f => (JsonNode)f)]) },
                        ["reason"] = new JsonObject { ["type"] = "string", ["maxLength"] = MaxReasonLength },
                        ["score"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 }
                    },
                    ["required"] = new JsonArray("name", "type", "fit", "reason", "score")
                }
            }
        },
        ["required"] = new JsonArray("concepts")
    };

    private static string? Text(JsonObject item, string key) =>
        item.TryGetPropertyValue(key, out var value) && value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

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
