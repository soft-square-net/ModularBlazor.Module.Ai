using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;

/// <summary>
/// The published posts whose text is closest to a text, best first (Search's <c>POST /api/search/similar-text</c>, as the
/// caller: hybrid, by meaning and words, in the text's own language). Best effort: no Search, no index, no right to search
/// or a text that is too short is an empty list, never a failure.
/// </summary>
public interface ISimilarPosts
{
    Task<IReadOnlyList<int>> PostsAsync(string text, int exceptPostId, int take, CallerCredentials caller, CancellationToken ct);
}

/// <summary>
/// Looks concepts up by id in the Keywords module, as the caller (<c>keywords.read</c>), with their names in
/// <paramref name="language"/>. Null when Keywords is not installed, not reachable or refuses the caller.
/// </summary>
public interface IConceptLookup
{
    Task<IReadOnlyList<ConceptMatch>?> LookupAsync(IReadOnlyList<int> ids, string language, CallerCredentials caller, CancellationToken ct);
}

/// <summary>One concept the similar posts carry: the share of the similar posts' weight on it (0 to 1) and how many of them carry it.</summary>
public sealed record ConceptVote(int ConceptId, double Share, int Posts, ConceptMatch? Concept);

/// <summary>What the similar posts say: how many were read (<see cref="PostsRead"/>, 0 when Search or Content could not be asked) and the concepts they carry.</summary>
public sealed record RelatedVotes(int PostsRead, IReadOnlyList<ConceptVote> Votes)
{
    public static RelatedVotes None { get; } = new(0, []);
}

/// <summary>The concepts of the posts most like a post, as votes for the concepts the post itself should carry.</summary>
public interface IRelatedConcepts
{
    Task<RelatedVotes> VotesAsync(PostForAi post, string culture, CallerCredentials caller, CancellationToken ct);
}

/// <summary>
/// <see cref="IRelatedConcepts"/> over Search, Content and Keywords, all as the caller (their permissions apply, so a
/// similar post the caller may not read, or concepts they may not see, are simply not counted):
/// <list type="number">
/// <item>Search's similar-text answers the published posts nearest the post's text (never the post itself);</item>
/// <item>each is read from Content, and its Keyword values (the properties of its field marked <c>x-reference: keyword</c>)
/// give the concept ids it carries;</item>
/// <item>a concept is weighted by the posts that carry it, nearer posts weighing more
/// (<see cref="KeywordVoting.RankWeight"/>);</item>
/// <item>Keywords names the voted concepts, in the language asked.</item>
/// </list>
/// Nothing is written and no concept is chosen: the votes only rank and confirm what the model named.
/// </summary>
public sealed class RelatedConceptsReader(ISimilarPosts similar, IPostReader posts, IFieldCatalog fields, IConceptLookup concepts,
    IOptions<AiOptions> options) : IRelatedConcepts
{
    /// <summary>The longest text sent to Search (its limit).</summary>
    public const int MaxSeedChars = 4000;

    public async Task<RelatedVotes> VotesAsync(PostForAi post, string culture, CallerCredentials caller, CancellationToken ct)
    {
        var take = Math.Clamp(options.Value.KeywordVotePosts, 0, 10);
        if (take == 0) return RelatedVotes.None;
        var seed = string.Join('\n', new[] { post.Title }.Concat(post.Texts).Where(t => !string.IsNullOrWhiteSpace(t)));
        if (seed.Length > MaxSeedChars) seed = seed[..MaxSeedChars];

        try
        {
            var ids = await similar.PostsAsync(seed, post.Id, take, caller, ct);
            var carried = new List<IReadOnlyList<int>>();
            var schemas = new Dictionary<(string, int), IReadOnlyList<string>>();
            foreach (var id in ids.Where(i => i != post.Id).Distinct().Take(take))
            {
                var other = await posts.GetAsync(id, caller, ct);
                if (other is null) continue; // not readable by this caller: not counted
                var key = (other.FieldKey, other.FieldVersion);
                if (!schemas.TryGetValue(key, out var keywordKeys))
                {
                    var schema = await fields.ContentSchemaAsync(other.FieldKey, other.FieldVersion, caller, ct);
                    schemas[key] = keywordKeys = schema is { } s ? GroupSchema.KeywordKeysOf(s) : [];
                }
                carried.Add(KeywordVoting.ConceptIds(other.RootContent, keywordKeys));
            }

            var votes = KeywordVoting.Tally(carried);
            if (votes.Count == 0) return new RelatedVotes(carried.Count, []);
            var named = await concepts.LookupAsync([.. votes.Select(v => v.ConceptId)], culture, caller, ct);
            var byId = (named ?? []).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
            // A concept Keywords did not return (retired, not visible to the caller) is not voted for: it could not be offered anyway.
            return new RelatedVotes(carried.Count, [.. votes.Where(v => byId.ContainsKey(v.ConceptId)).Select(v => v with { Concept = byId[v.ConceptId] })]);
        }
        catch (ModuleUnavailableException)
        {
            return RelatedVotes.None;
        }
    }
}

/// <summary>The arithmetic of the votes, pure so it is tested without a server.</summary>
public static class KeywordVoting
{
    /// <summary>A like concept confirms a name the model gave when this many similar posts carry it ...</summary>
    public const int MinPostsToConfirm = 2;

    /// <summary>... and this share of their weight.</summary>
    public const double MinShareToConfirm = 0.35;

    /// <summary>A concept the model did not name is offered by the votes alone only when this share of the similar posts carries it (at least two posts).</summary>
    public const double MinPostShareToOffer = 0.7;

    /// <summary>The best score a concept offered by the votes alone gets: below a confident model pick that the votes confirm.</summary>
    public const double MaxVotedOnlyScore = 0.55;

    /// <summary>How the model's score and the share of the votes combine for a concept the model named and Keywords has by that very name.</summary>
    public const double ModelWeight = 0.8;
    public const double VoteWeight = 0.2;

    /// <summary>The weight of the similar post at <paramref name="rank"/> (0 = the nearest): 1, 0.8, 0.67, 0.57, 0.5 ...</summary>
    public static double RankWeight(int rank) => 1.0 / (1 + 0.25 * rank);

    /// <summary>The Keyword values (<c>x-reference: keyword</c>, not a lookup) of a field's content schema, in every group.</summary>
    public static IReadOnlyList<int> ConceptIds(JsonElement content, IReadOnlyList<string> keywordKeys)
    {
        var ids = new List<int>();
        if (content.ValueKind != JsonValueKind.Object) return ids;
        foreach (var key in keywordKeys)
        {
            if (!content.TryGetProperty(key, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray()) Add(ids, item);
            else Add(ids, value);
        }
        return [.. ids.Distinct()];
    }

    private static void Add(List<int> ids, JsonElement value)
    {
        var id = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var n) => n,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) => n,
            _ => 0
        };
        if (id > 0) ids.Add(id);
    }

    /// <summary>
    /// The concepts the similar posts carry (<paramref name="perPost"/>: nearest first, each post's concept ids): a concept's
    /// share is the weight of the posts carrying it over the weight of all of them. Strongest first, ties by id.
    /// </summary>
    public static IReadOnlyList<ConceptVote> Tally(IReadOnlyList<IReadOnlyList<int>> perPost)
    {
        if (perPost.Count == 0) return [];
        var total = perPost.Select((_, rank) => RankWeight(rank)).Sum();
        var weight = new Dictionary<int, double>();
        var count = new Dictionary<int, int>();
        for (var rank = 0; rank < perPost.Count; rank++)
            foreach (var id in perPost[rank].Distinct())
            {
                weight[id] = weight.GetValueOrDefault(id) + RankWeight(rank);
                count[id] = count.GetValueOrDefault(id) + 1;
            }

        return [.. weight.OrderByDescending(w => w.Value).ThenBy(w => w.Key)
            .Select(w => new ConceptVote(w.Key, Math.Round(w.Value / total, 4), count[w.Key], null))];
    }

    /// <summary>The score of a concept the model named, when the votes are known: the votes lift what the similar posts confirm.</summary>
    public static double Blend(double model, ConceptVote? vote, bool votesKnown)
    {
        if (!votesKnown) return model;
        return Math.Round(Math.Clamp(ModelWeight * model + VoteWeight * (vote?.Share ?? 0), 0, 1), 4);
    }

    /// <summary>The posts that must carry a concept before the votes alone may offer it: most of the <paramref name="postsRead"/>, never fewer than two.</summary>
    public static int PostsToOffer(int postsRead) => Math.Max(2, (int)Math.Ceiling(MinPostShareToOffer * postsRead));

    /// <summary>Whether the votes alone may put a concept the model did not name before the editor: most of the similar posts carry it.</summary>
    public static bool Offerable(ConceptVote vote, int postsRead) => vote.Posts >= PostsToOffer(postsRead);

    /// <summary>Whether the votes confirm that a like concept is the one the model's name stands for: enough similar posts carry it.</summary>
    public static bool Confirms(ConceptVote vote) => vote.Posts >= MinPostsToConfirm && vote.Share >= MinShareToConfirm;

    /// <summary>
    /// Folds a name the way Keywords compares names (case, diacritics, Arabic letter forms, the article), so "New Cairo" and
    /// "new cairo", or two spellings of an Arabic name, count as one when two suggestions are compared.
    /// </summary>
    public static string Fold(string name)
    {
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var c in name.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormKD))
        {
            if (c is >= 'ً' and <= 'ْ' or 'ٰ' or 'ـ') continue;
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(c switch
            {
                'أ' or 'إ' or 'آ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                _ when char.IsLetterOrDigit(c) => c,
                _ => ' '
            });
        }
        var words = builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Length > 3 && w.StartsWith("ال", StringComparison.Ordinal) ? w[2..] : w);
        return string.Join(' ', words);
    }
}
