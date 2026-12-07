// The SEO eval of Module.Ai. For every post in eval/data/*.jsonl it runs the module's SeoCapability (the same prompt,
// schema, parsing and repair retry as in production) against an Ollama model, on the starter post kind's seo group
// (a description of at most 300 characters, and Keyword references), then scores the proposal:
//   schema   the answer passed the check (the description is required text of at most 300 characters), after at most
//            one repair;
//   lengths  the description is 70-300 characters;
//   keywords token F1 between the keyword names the model proposed (the candidates the editor looks up) and the
//            reference keywords (Arabic normalized: diacritics, alef forms, taa marbuta, alef maqsura, the article "al");
//   latency  seconds per post (p50, p95), the repair included.
// Writes every answer and score to eval/results/{model}-{time}.jsonl and prints the summary per language.
//
//   dotnet run -c Release --project eval/Ai.Eval -- --model qwen3:14b [--endpoint http://localhost:11434]
//       [--culture ar|en] [--limit 10] [--min-schema 0.95] [--suite seo|formats|compose|analyze]
// --suite keywords runs the keyword-suggestion eval (KeywordsEval.cs); --suite formats runs the format eval instead (FormatEval.cs); --suite compose the compose and rephrase eval (ComposeEval.cs).
// Exit code 1 when the schema pass rate is below --min-schema (default 0: report only).
// --report <file> [--role baseline|candidate] also writes the A6 eval report (POST /api/ai/training/adapters/{id}/eval body):
// the scores per culture and the eval set's name and SHA-256, so the promotion gate compares two models on the same set.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using OllamaSharp;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture; // the report reads the same on every machine
var args_ = Args.Parse(args);
var root = Repo.Root();
if (args_.Suite == "formats") return await FormatEval.RunAsync(args_, root);
if (args_.Suite == "compose") return await ComposeEval.RunAsync(args_, root);
if (args_.Suite == "analyze") return await AnalyzeEval.RunAsync(args_, root);
if (args_.Suite == "keywords") return await KeywordsEval.RunAsync(args_, root);
var posts = Directory.GetFiles(Path.Combine(root, "eval", "data"), "*.jsonl")
    .SelectMany(File.ReadAllLines)
    .Where(line => line.Trim().Length > 0)
    .Select(line => JsonSerializer.Deserialize<EvalPost>(line, JsonSerializerOptions.Web)!)
    .Where(p => args_.Culture is null || p.Culture == args_.Culture)
    .GroupBy(p => p.Culture)
    .SelectMany(g => args_.Limit is { } limit ? g.Take(limit) : g)
    .ToList();

Console.WriteLine($"SEO eval: {posts.Count} posts, model {args_.Model} at {args_.Endpoint}");
var resultsDir = Directory.CreateDirectory(Path.Combine(root, "eval", "results")).FullName;
var resultsFile = Path.Combine(resultsDir, $"{Safe(args_.Model)}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl");

using var http = new HttpClient { BaseAddress = new Uri(args_.Endpoint.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
using var chat = new OllamaApiClient(http, args_.Model);
var catalog = new EvalCatalog();
var scores = new List<Score>();
await using var output = new StreamWriter(resultsFile, append: false, Encoding.UTF8);

for (var i = 0; i < posts.Count; i++)
{
    var post = posts[i];
    var reader = new EvalReader(post, i + 1);
    var capability = new SeoCapability(reader, catalog, new NoKeywords(), Options.Create(new AiOptions()));
    var job = new AiJob($"eval-{post.Id}", "eval", "eval", "seo",
        new RouteDecision("ollama", null, args_.Endpoint, args_.Model, false, null, null), DateTimeOffset.UtcNow);
    var request = JsonSerializer.SerializeToElement(new SeoRequest(i + 1, post.Culture), JsonSerializerOptions.Web);
    var usage = new UsageTally();

    var watch = Stopwatch.StartNew();
    CapabilityOutcome? outcome = null;
    string? error = null;
    try
    {
        outcome = await capability.RunAsync(new CapabilityRun(job, request, new CallerCredentials(null, "eval"), chat, new NoOutput(), usage), CancellationToken.None);
    }
    catch (Exception ex)
    {
        error = ex.Message;
    }

    watch.Stop();
    var proposal = outcome?.Patches.FirstOrDefault(p => p.Values is not null)?.Values?.Set;
    string[] keywords = [.. outcome?.Patches.FirstOrDefault(p => p.Keywords is not null)?.Keywords?.Candidates.Select(c => c.Label) ?? []];
    var valid = outcome is { Invalid: false } && proposal is not null;
    var score = Score.Of(post, proposal, keywords, valid, watch.Elapsed, usage, error);
    scores.Add(score);
    await output.WriteLineAsync(JsonSerializer.Serialize(new { post.Id, post.Culture, proposal, keywords, score, issues = outcome?.Issues }, JsonSerializerOptions.Web));
    Console.WriteLine($"  {post.Id}: schema {(score.Schema ? "ok" : "FAIL")}, lengths {(score.Lengths ? "ok" : "no")}, keywords F1 {score.KeywordF1:0.00}, {score.Seconds:0.0}s{(error is null ? "" : $" ({error})")}");
}

Console.WriteLine();
Console.WriteLine($"{"culture",-8} {"posts",5} {"schema",7} {"lengths",8} {"kw F1",6} {"p50 s",6} {"p95 s",6} {"tokens",8}");
foreach (var group in scores.GroupBy(s => s.Culture).Append(scores.GroupBy(_ => "all").Single()))
{
    var list = group.ToList();
    var seconds = list.Select(s => s.Seconds).Order().ToList();
    Console.WriteLine($"{group.Key,-8} {list.Count,5} {Rate(list, s => s.Schema),7:P0} {Rate(list, s => s.Lengths),8:P0} " +
                      $"{list.Average(s => s.KeywordF1),6:0.00} {Percentile(seconds, 0.5),6:0.0} {Percentile(seconds, 0.95),6:0.0} {list.Sum(s => s.Tokens),8}");
}

Console.WriteLine($"\nAnswers and scores: {resultsFile}");
return Rate(scores, s => s.Schema) < args_.MinSchema ? 1 : 0;

static double Rate(IReadOnlyCollection<Score> scores, Func<Score, bool> passed) => scores.Count == 0 ? 0 : scores.Count(passed) / (double)scores.Count;

static double Percentile(IReadOnlyList<double> sorted, double p) =>
    sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));

/// <summary>One post of the eval set, with the values an editor would write.</summary>
internal sealed record EvalPost(string Id, string Culture, string Title, string Body, EvalReference Reference);

internal sealed record EvalReference(string Description, string[] Keywords);

internal sealed record Score(string Culture, bool Schema, bool Lengths, double KeywordF1, double Seconds, long Tokens, string? Error)
{
    public static Score Of(EvalPost post, JsonElement? proposal, string[] keywords, bool valid, TimeSpan elapsed, UsageTally usage, string? error)
    {
        var lengths = Text(proposal, "description").Length is >= 70 and <= EvalCatalog.MaxDescription;
        return new Score(post.Culture, valid, lengths, Overlap.F1(keywords, post.Reference.Keywords), elapsed.TotalSeconds,
            usage.InputTokens + usage.OutputTokens, error);
    }

    private static string Text(JsonElement? value, string key) =>
        value is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty(key, out var t) && t.ValueKind == JsonValueKind.String
            ? new StringInfo(t.GetString()!.Trim()).String
            : "";
}

/// <summary>Token F1 of two keyword lists, after normalization (Arabic letter forms, diacritics, the article, case).</summary>
internal static class Overlap
{
    public static double F1(IEnumerable<string> proposed, IEnumerable<string> reference)
    {
        var p = Tokens(proposed);
        var r = Tokens(reference);
        if (p.Count == 0 || r.Count == 0) return 0;
        var common = p.Intersect(r).Count();
        if (common == 0) return 0;
        double precision = common / (double)p.Count, recall = common / (double)r.Count;
        return 2 * precision * recall / (precision + recall);
    }

    private static HashSet<string> Tokens(IEnumerable<string> keywords) =>
        keywords.SelectMany(k => Normalize(k).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(t => t.Length > 3 && t.StartsWith("ال", StringComparison.Ordinal) ? t[2..] : t)
            .Where(t => t.Length > 1)
            .ToHashSet(StringComparer.Ordinal);

    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant())
        {
            if (c is >= 'ً' and <= 'ْ' or 'ٰ' or 'ـ') continue; // diacritics, dagger alef, tatweel
            builder.Append(c switch
            {
                'أ' or 'إ' or 'آ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                _ when char.IsLetterOrDigit(c) => c,
                _ => ' '
            });
        }
        return builder.ToString();
    }
}

/// <summary>The post as Content would give it: the seo values empty, the body as the text.</summary>
internal sealed class EvalReader(EvalPost post, int id) : IPostReader
{
    public Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult<PostForAi?>(new PostForAi(id, 1, post.Title, EvalCatalog.FieldKey, 1,
            JsonSerializer.SerializeToElement(new { headline = post.Title, body = post.Body }),
            JsonSerializer.SerializeToElement(new { }), [post.Body]));
}

/// <summary>
/// The starter post kind as DynamicFields publishes it (main values, and the seo group: a description of at most 300
/// characters and Keyword references, which hold concept ids), and its check of the description, with DynamicFields'
/// issue paths (/content/{key}). The keywords are never written by the model, so there is nothing of theirs to check.
/// </summary>
internal sealed class EvalCatalog : IFieldCatalog
{
    public const string FieldKey = "post";
    public const int MaxDescription = 300;

    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "headline": { "type": "string", "title": "Headline", "x-group": "main" },
            "body": { "type": "string", "title": "Body", "x-group": "main" },
            "description": { "type": "string", "title": "Description", "description": "The summary in search results and shares.", "minLength": 1, "maxLength": 300, "x-group": "seo", "x-schemaOrg": "description" },
            "keywords": { "type": "array", "title": "Keywords", "x-group": "seo", "x-schemaOrg": "keywords",
                          "items": { "type": "string", "minLength": 1, "maxLength": 64, "x-reference": "keyword" } }
          },
          "required": ["headline", "description"]
        }
        """).RootElement;

    public Task<JsonElement?> ContentSchemaAsync(string fieldKey, int version, CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult<JsonElement?>(Schema);

    public Task<IReadOnlyList<FieldIssue>> ValidateAsync(string fieldKey, int version, JsonElement content, JsonElement style,
        CallerCredentials caller, CancellationToken ct)
    {
        var issues = new List<FieldIssue>();
        const string path = "/content/description";
        if (!content.TryGetProperty("description", out var value)) issues.Add(new(path, "Required."));
        else if (value.ValueKind != JsonValueKind.String) issues.Add(new(path, "Must be text."));
        else if (string.IsNullOrWhiteSpace(value.GetString())) issues.Add(new(path, "Must not be empty."));
        else if (value.GetString()!.Length > MaxDescription)
            issues.Add(new(path, $"At most {MaxDescription} characters (it has {value.GetString()!.Length})."));
        return Task.FromResult<IReadOnlyList<FieldIssue>>(issues);
    }
}

internal sealed class NoOutput : IJobOutput
{
    public void Append(string text) { }
}

internal sealed record Args(string Endpoint, string Model, string? Culture, int? Limit, double MinSchema, string Suite = "seo",
    string EmbedEndpoint = "http://localhost:11434", string EmbedModel = "bge-m3", int Votes = 5, double MinF1 = 0,
    string? Report = null, string Role = "candidate")
{
    public static Args Parse(string[] args)
    {
        string? Value(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        return new Args(
            Value("--endpoint") ?? Environment.GetEnvironmentVariable("OLLAMA_ENDPOINT") ?? "http://localhost:11434",
            Value("--model") ?? "qwen3:8b",
            Value("--culture"),
            int.TryParse(Value("--limit"), out var limit) ? limit : null,
            double.TryParse(Value("--min-schema"), CultureInfo.InvariantCulture, out var min) ? min : 0,
            (Value("--suite") ?? "seo").Trim().ToLowerInvariant(),
            Value("--embed-endpoint") ?? Environment.GetEnvironmentVariable("OLLAMA_EMBED_ENDPOINT") ?? "http://localhost:11434",
            Value("--embed-model") ?? "bge-m3",
            int.TryParse(Value("--votes"), out var votes) ? votes : 5,
            double.TryParse(Value("--min-f1"), CultureInfo.InvariantCulture, out var minF1) ? minF1 : 0,
            Value("--report"),
            Value("--role") ?? "candidate");
    }
}

internal static class Repo
{
    public static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "eval", "data"))) return dir.FullName;
        return Directory.GetCurrentDirectory();
    }
}

/// <summary>The eval scores the model's names, not Keywords' matching: no Keywords module.</summary>
internal sealed class NoKeywords : IKeywordMatcher
{
    public Task<IReadOnlyList<TermMatch>?> MatchAsync(ConceptMatchRequest request, CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TermMatch>?>(null);
}

/// <summary>
/// The A6 eval report: what <c>POST /api/ai/training/adapters/{id}/eval</c> takes. The eval set is named <c>seo-v1</c> and identified
/// by the SHA-256 of eval/data/*.jsonl (file names and bytes, in order), so a report made on other data never passes the gate.
/// </summary>
internal static class EvalReport
{
    public static async Task WriteAsync(string file, Args args, string root, IReadOnlyList<Score> scores)
    {
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var path in Directory.GetFiles(Path.Combine(root, "eval", "data"), "*.jsonl").Order(StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            sha.AppendData(await File.ReadAllBytesAsync(path));
        }

        var cultures = scores.GroupBy(s => s.Culture).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g =>
        {
            var list = g.ToList();
            var seconds = list.Select(s => s.Seconds).Order().ToList();
            return new
            {
                n = list.Count,
                schemaPass = list.Count(s => s.Schema) / (double)list.Count,
                lengthPass = list.Count(s => s.Lengths) / (double)list.Count,
                keywordF1 = list.Average(s => s.KeywordF1),
                p95Seconds = Percentile(seconds, 0.95)
            };
        });
        var report = new { role = args.Role, model = args.Model, evalSet = "seo-v1", evalSetHash = Convert.ToHexStringLower(sha.GetHashAndReset()), cultures };
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        Console.WriteLine($"Eval report ({args.Role}): {file}");
    }

    private static double Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
}
