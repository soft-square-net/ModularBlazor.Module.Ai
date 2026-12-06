// The keyword-suggestion eval of Module.Ai (A3). For every post in eval/data/keywords/posts.jsonl it runs the module's own
// KeywordsCapability (the same prompt, schema, parsing, matching and voting as the `keywords` job) against an Ollama model, with
//   - Keywords simulated by eval/data/keywords/concepts.json: the same scoring as Keywords' POST /concepts/match (1 equal,
//     0.8 / 0.7 / 0.5 for containment; "exact" when a shown label equals the name; Arabic letter forms folded);
//   - Search simulated by embeddings: the other posts of the same language, ranked by cosine similarity of their bge-m3
//     vectors to the post's text (Ollama /api/embed), leave-one-out; the real RelatedConceptsReader reads their keywords and
//     tallies the votes exactly as in production.
// The model answers once per post; the answer is then ranked twice from the same words, so the difference is the votes alone:
//   model only   the concepts Keywords has by that very name or like it, no similar posts (request.Related = false);
//   + votes      the same answer ranked and confirmed by the similar posts.
// Per language and overall it reports, against the reference concepts of each post (ids, chosen by the post's editor):
//   precision, recall and F1 of the existing concepts offered (suggestions with a concept id), micro-averaged;
//   new      names no concept has, per post (they are the editor's to create, never the server's);
//   dups     the same concept offered twice, or two new names that read alike (must be 0);
//   shadow   new names that are really an existing concept's label (must be 0: a name Keywords has is that concept);
//   votes-only  concepts offered by the votes alone (the model did not name them): how many, and how many were right.
// Writes every answer to eval/results/keywords-{model}-{time}.jsonl.
//
//   dotnet run -c Release --project eval/Ai.Eval -- --suite keywords --model qwen3:4b [--embed-endpoint http://localhost:11434]
//       [--embed-model bge-m3] [--culture ar|en] [--limit 10] [--votes 5] [--min-f1 0.0]
// Exit code 1 when F1 with votes is below --min-f1, or when anything is duplicated (default: report only for F1).

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

internal static class KeywordsEval
{
    public static async Task<int> RunAsync(Args args, string root)
    {
        var dir = Path.Combine(root, "eval", "data", "keywords");
        var concepts = JsonSerializer.Deserialize<List<EvalConcept>>(File.ReadAllText(Path.Combine(dir, "concepts.json")), JsonSerializerOptions.Web)!;
        var all = File.ReadAllLines(Path.Combine(dir, "posts.jsonl")).Where(l => l.Trim().Length > 0)
            .Select(l => JsonSerializer.Deserialize<KeywordPost>(l, JsonSerializerOptions.Web)!).ToList();
        for (var i = 0; i < all.Count; i++) all[i] = all[i] with { Number = i + 1 };
        var subjects = all.Where(p => args.Culture is null || p.Culture == args.Culture)
            .GroupBy(p => p.Culture).SelectMany(g => args.Limit is { } limit ? g.Take(limit) : g).ToList();

        Console.WriteLine($"Keywords eval: {subjects.Count} posts of {all.Count} (the others vote), model {args.Model} at {args.Endpoint}, embeddings {args.EmbedModel} at {args.EmbedEndpoint}");
        var resultsFile = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "eval", "results")).FullName,
            $"keywords-{Safe(args.Model)}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl");

        using var embedHttp = new HttpClient { BaseAddress = new Uri(args.EmbedEndpoint.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
        var corpus = await Embeddings.OfAsync(embedHttp, args.EmbedModel, [.. all.Select(Seed)]);
        using var http = new HttpClient { BaseAddress = new Uri(args.Endpoint.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
        using var inner = new soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers.NoThinkChatClient(new OllamaApiClient(http, args.Model));

        var keywords = new EvalKeywords(concepts);
        var catalog = new KeywordFieldCatalog();
        var options = Options.Create(new AiOptions { KeywordVotePosts = args.Votes });
        var caller = new CallerCredentials(null, "eval");
        var rows = new List<KwRow>();
        await using var output = new StreamWriter(resultsFile, append: false, Encoding.UTF8);

        foreach (var post in subjects)
        {
            var reader = new EvalPosts(all, post.Number);
            var similar = new EvalSimilar(all, corpus, embedHttp, args.EmbedModel);
            var related = new RelatedConceptsReader(similar, reader, catalog, keywords, options);
            var capability = new KeywordsCapability(reader, keywords, options, related);
            var chat = new ReplayChat(inner);
            var take = 10;

            async Task<(CapabilityOutcome? Outcome, double Seconds, long Tokens, string? Error)> RunAsync(bool withVotes)
            {
                var job = new AiJob($"eval-{post.Id}", "eval", "eval", "keywords",
                    new RouteDecision("ollama", null, args.Endpoint, args.Model, false, null, null), DateTimeOffset.UtcNow);
                var request = JsonSerializer.SerializeToElement(new ConceptsRequest(post.Number, post.Culture, [], [], take, withVotes), JsonSerializerOptions.Web);
                var usage = new UsageTally();
                var watch = Stopwatch.StartNew();
                try
                {
                    var outcome = await capability.RunAsync(new CapabilityRun(job, request, caller, chat, new NoOutput(), usage), CancellationToken.None);
                    return (outcome, watch.Elapsed.TotalSeconds, usage.InputTokens + usage.OutputTokens, null);
                }
                catch (Exception ex)
                {
                    return (null, watch.Elapsed.TotalSeconds, usage.InputTokens + usage.OutputTokens, ex.Message);
                }
            }

            var modelOnly = await RunAsync(false);   // the model speaks; the answer is recorded
            chat.Replay = true;
            var voted = await RunAsync(true);        // the same answer, ranked with the similar posts' votes

            var reference = post.Concepts.ToHashSet();
            var a = KwScore.Of(modelOnly.Outcome, reference, keywords);
            var b = KwScore.Of(voted.Outcome, reference, keywords);
            rows.Add(new KwRow(post.Culture, a, b, modelOnly.Seconds, voted.Seconds, modelOnly.Tokens, modelOnly.Error ?? voted.Error));
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                post.Id, post.Culture, reference = post.Concepts,
                modelOnly = Show(modelOnly.Outcome), withVotes = Show(voted.Outcome), error = modelOnly.Error ?? voted.Error
            }, JsonSerializerOptions.Web));
            Console.WriteLine($"  {post.Id}: model-only P {a.Precision:0.00} R {a.Recall:0.00} | +votes P {b.Precision:0.00} R {b.Recall:0.00}, " +
                              $"{b.Offered} existing, {b.New} new, {voted.Outcome?.Patches.FirstOrDefault()?.Concepts?.RelatedPosts ?? 0} similar posts, {modelOnly.Seconds:0.0}s{(modelOnly.Error is null ? "" : $" ({modelOnly.Error})")}");
        }

        Console.WriteLine();
        Console.WriteLine($"{"culture",-8} {"posts",5} {"run",-11} {"prec",5} {"recall",6} {"F1",5} {"exist/p",7} {"new/p",6} {"dups",5} {"shadow",6} {"votes-only",12} {"p50 s",6}");
        var exit = 0;
        foreach (var group in rows.GroupBy(r => r.Culture).Append(rows.GroupBy(_ => "all").Single()))
        {
            var list = group.ToList();
            var seconds = list.Select(r => r.ModelSeconds).Order().ToList();
            foreach (var (name, pick) in new (string, Func<KwRow, KwScore>)[] { ("model only", r => r.ModelOnly), ("+ votes", r => r.WithVotes) })
            {
                var scores = list.Select(pick).ToList();
                var tp = scores.Sum(s => s.Correct);
                var offered = scores.Sum(s => s.Offered);
                var reference = scores.Sum(s => s.ReferenceCount);
                double p = offered == 0 ? 0 : tp / (double)offered, r = reference == 0 ? 0 : tp / (double)reference;
                var f1 = p + r == 0 ? 0 : 2 * p * r / (p + r);
                var votesOnly = scores.Sum(s => s.VotesOnly);
                var votesOnlyRight = scores.Sum(s => s.VotesOnlyCorrect);
                Console.WriteLine($"{group.Key,-8} {list.Count,5} {name,-11} {p,5:0.00} {r,6:0.00} {f1,5:0.00} {offered / (double)list.Count,7:0.0} {scores.Sum(s => s.New) / (double)list.Count,6:0.0} " +
                                  $"{scores.Sum(s => s.Duplicates),5} {scores.Sum(s => s.Shadowed),6} {$"{votesOnlyRight}/{votesOnly}",12} {Percentile(seconds, 0.5),6:0.0}");
                if (group.Key == "all" && name == "+ votes" && (f1 < args.MinF1 || scores.Sum(s => s.Duplicates) > 0)) exit = 1;
            }
        }

        Console.WriteLine($"\nAnswers and scores: {resultsFile}");
        return exit;
    }

    internal static string Seed(KeywordPost post) => $"{post.Title}\n{post.Body}";

    private static object? Show(CapabilityOutcome? outcome) =>
        outcome?.Patches.FirstOrDefault()?.Concepts is { } c
            ? new { c.RelatedPosts, suggestions = c.Suggestions.Select(s => new { s.Name, s.ConceptId, s.Basis, s.Votes, s.Score, s.Type }) }
            : null;

    private static double Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));
}

internal sealed record EvalConcept(int Id, string Type, Dictionary<string, List<string>> Labels);

internal sealed record KeywordPost(string Id, string Culture, string Title, string Body, List<int> Concepts)
{
    /// <summary>Its id in the eval's Content (1-based, in file order).</summary>
    public int Number { get; init; }
}

internal sealed record KwRow(string Culture, KwScore ModelOnly, KwScore WithVotes, double ModelSeconds, double VotedSeconds, long Tokens, string? Error);

/// <summary>What one run offered, scored against the post's reference concepts.</summary>
internal sealed record KwScore(int Offered, int Correct, int ReferenceCount, int New, int Duplicates, int Shadowed, int VotesOnly, int VotesOnlyCorrect)
{
    public double Precision => Offered == 0 ? 0 : Correct / (double)Offered;
    public double Recall => ReferenceCount == 0 ? 0 : Correct / (double)ReferenceCount;

    public static KwScore Of(CapabilityOutcome? outcome, HashSet<int> reference, EvalKeywords keywords)
    {
        var suggestions = outcome?.Patches.FirstOrDefault()?.Concepts?.Suggestions ?? [];
        var existing = suggestions.Where(s => s.ConceptId is not null).ToList();
        var ids = existing.Select(s => int.Parse(s.ConceptId!, CultureInfo.InvariantCulture)).ToList();
        var news = suggestions.Where(s => s.ConceptId is null).ToList();
        var folded = news.Select(s => KeywordVoting.Fold(s.Name)).ToList();
        var duplicates = ids.Count - ids.Distinct().Count() + folded.Count - folded.Distinct().Count();
        // A new name that is a shown label of a concept would have been that concept: Keywords' exact match failed us.
        var shadowed = news.Count(s => keywords.HasLabel(s.Name));
        var votesOnly = existing.Where(s => s.Basis == SuggestionBases.Votes).ToList();
        return new KwScore(ids.Count, ids.Count(reference.Contains), reference.Count, news.Count, duplicates, shadowed,
            votesOnly.Count, votesOnly.Count(s => reference.Contains(int.Parse(s.ConceptId!, CultureInfo.InvariantCulture))));
    }
}

/// <summary>Keywords as the eval's concept list: the same scoring as POST /concepts/match, and the lookup of names.</summary>
internal sealed class EvalKeywords(IReadOnlyList<EvalConcept> concepts) : IKeywordMatcher, IConceptLookup
{
    private static string Key(string text) => KeywordVoting.Fold(text);

    /// <summary>Keywords' ConceptMatching.Score: 1 equal, 0.8 starts with as whole words, 0.7 holds as whole words, 0.5 holds at all (three letters or more).</summary>
    private static double MatchScore(string term, string label)
    {
        if (term.Length == 0 || label.Length == 0) return 0;
        if (term == label) return 1;
        var (shorter, longer) = term.Length <= label.Length ? (term, label) : (label, term);
        if (longer.StartsWith(shorter + " ", StringComparison.Ordinal)) return 0.8;
        if ($" {longer} ".Contains($" {shorter} ", StringComparison.Ordinal)) return 0.7;
        if (shorter.Length >= 3 && longer.Contains(shorter, StringComparison.Ordinal)) return 0.5;
        return 0;
    }

    private static string NameIn(EvalConcept concept, string? language) =>
        (language is not null && concept.Labels.TryGetValue(language, out var own) && own.Count > 0 ? own : concept.Labels.Values.First(l => l.Count > 0))[0];

    public bool HasLabel(string name) => concepts.Any(c => c.Labels.Values.SelectMany(l => l).Any(l => Key(l) == Key(name)));

    public Task<IReadOnlyList<TermMatch>?> MatchAsync(ConceptMatchRequest request, CallerCredentials caller, CancellationToken ct)
    {
        var answer = new List<TermMatch>();
        foreach (var term in request.Terms)
        {
            var key = Key(term);
            var scored = new List<(EvalConcept Concept, double Score, bool Exact)>();
            foreach (var concept in concepts)
            {
                var best = concept.Labels.Values.SelectMany(l => l).Select(l => MatchScore(key, Key(l))).DefaultIfEmpty(0).Max();
                if (best > 0) scored.Add((concept, best, concept.Labels.Values.SelectMany(l => l).Any(l => Key(l) == key)));
            }
            var top = scored.OrderByDescending(s => s.Score).ThenBy(s => NameIn(s.Concept, request.Language).Length).ThenBy(s => s.Concept.Id).Take(5).ToList();
            answer.Add(new TermMatch(term, top.Any(s => s.Exact),
                [.. top.Select(s => new ConceptMatch(s.Concept.Id, NameIn(s.Concept, request.Language), s.Concept.Type, null, s.Score))]));
        }
        return Task.FromResult<IReadOnlyList<TermMatch>?>(answer);
    }

    public Task<IReadOnlyList<ConceptMatch>?> LookupAsync(IReadOnlyList<int> ids, string language, CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ConceptMatch>?>([.. concepts.Where(c => ids.Contains(c.Id)).Select(c => new ConceptMatch(c.Id, NameIn(c, language), c.Type, null, 1))]);
}

/// <summary>
/// The posts as Content gives them: the post under test with no keywords yet; every other post carries its reference
/// concepts in the starter kind's Keyword value (what a real editor chose), which is what the votes read.
/// </summary>
internal sealed class EvalPosts(IReadOnlyList<KeywordPost> posts, int subject) : IPostReader
{
    public Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct)
    {
        if (postId < 1 || postId > posts.Count) return Task.FromResult<PostForAi?>(null);
        var post = posts[postId - 1];
        var keywords = postId == subject ? [] : post.Concepts.Select(c => c.ToString(CultureInfo.InvariantCulture)).ToList();
        var content = JsonSerializer.SerializeToElement(new { headline = post.Title, body = post.Body, keywords }, JsonSerializerOptions.Web);
        return Task.FromResult<PostForAi?>(new PostForAi(postId, 1, post.Title, "post", 1, content, JsonSerializer.SerializeToElement(new { }), [post.Body]));
    }
}

/// <summary>The starter kind's schema: its <c>keywords</c> value points at Keywords concepts.</summary>
internal sealed class KeywordFieldCatalog : IFieldCatalog
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        { "type": "object", "properties": {
            "headline": { "type": "string", "x-group": "main" },
            "body": { "type": "string", "x-group": "main" },
            "keywords": { "type": "array", "x-group": "seo", "items": { "type": "string", "x-reference": "keyword" } } } }
        """).RootElement;

    public Task<JsonElement?> ContentSchemaAsync(string fieldKey, int version, CallerCredentials caller, CancellationToken ct) => Task.FromResult<JsonElement?>(Schema);

    public Task<IReadOnlyList<FieldIssue>> ValidateAsync(string fieldKey, int version, JsonElement content, JsonElement style, CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FieldIssue>>([]);
}

/// <summary>
/// Search's similar-text, by embeddings: the same-language posts nearest the text by cosine similarity of bge-m3 vectors,
/// the post itself left out (leave-one-out).
/// </summary>
internal sealed class EvalSimilar(IReadOnlyList<KeywordPost> posts, float[][] corpus, HttpClient http, string model) : ISimilarPosts
{
    public async Task<IReadOnlyList<int>> PostsAsync(string text, int exceptPostId, int take, CallerCredentials caller, CancellationToken ct)
    {
        var culture = posts[exceptPostId - 1].Culture;
        var query = (await Embeddings.OfAsync(http, model, [text]))[0];
        return [.. Enumerable.Range(0, posts.Count)
            .Where(i => posts[i].Culture == culture && i + 1 != exceptPostId)
            .OrderByDescending(i => Embeddings.Cosine(query, corpus[i]))
            .Take(take).Select(i => i + 1)];
    }
}

internal static class Embeddings
{
    public static async Task<float[][]> OfAsync(HttpClient http, string model, IReadOnlyList<string> texts)
    {
        using var response = await http.PostAsJsonAsyncCompat("api/embed", new { model, input = texts });
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. body.RootElement.GetProperty("embeddings").EnumerateArray().Select(v => v.EnumerateArray().Select(x => x.GetSingle()).ToArray())];
    }

    public static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb) + 1e-12);
    }

    private static Task<HttpResponseMessage> PostAsJsonAsyncCompat(this HttpClient http, string path, object body) =>
        http.PostAsync(path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
}

/// <summary>Asks the model on the first pass and records its answers; on the second pass it replays them, so both rankings start from the same words.</summary>
internal sealed class ReplayChat(IChatClient inner) : IChatClient
{
    private readonly List<(List<ChatResponseUpdate> Updates, string Text)> _recorded = [];
    private int _next;
    private bool _replay;

    public bool Replay
    {
        get => _replay;
        set { _replay = value; _next = 0; }
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        inner.GetResponseAsync(messages, options, cancellationToken);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_replay && _next < _recorded.Count)
        {
            foreach (var update in _recorded[_next++].Updates) yield return update;
            yield break;
        }

        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in inner.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            updates.Add(update);
            yield return update;
        }
        _recorded.Add((updates, string.Concat(updates.Select(u => u.Text))));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

    public void Dispose() { }
}
