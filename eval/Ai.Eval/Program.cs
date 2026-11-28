// The SEO eval of Module.Ai. For every post in eval/data/*.jsonl it runs the module's SeoCapability (the same prompt,
// schema, parsing and repair retry as in production) against an Ollama model, then scores the proposal:
//   schema   the answer passed the check (required values, types, maxLength, maxItems), after at most one repair;
//   lengths  metaTitle 20-60 characters, metaDescription 70-160 (the newsroom's SEO rules);
//   keywords token F1 between the proposed and the reference keywords (Arabic normalized: diacritics, alef forms,
//            taa marbuta, alef maqsura, the article "al");
//   latency  seconds per post (p50, p95), the repair included.
// Writes every answer and score to eval/results/{model}-{time}.jsonl and prints the summary per language.
//
//   dotnet run -c Release --project eval/Ai.Eval -- --model qwen3:14b [--endpoint http://localhost:11434]
//       [--culture ar|en] [--limit 10] [--min-schema 0.95]
// Exit code 1 when the schema pass rate is below --min-schema (default 0: report only).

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
    var capability = new SeoCapability(reader, catalog, Options.Create(new AiOptions()));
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
    var proposal = outcome?.Patches.FirstOrDefault()?.Values?.Set;
    var score = Score.Of(post, proposal, outcome is { Invalid: false, Patches.Count: > 0 }, watch.Elapsed, usage, error);
    scores.Add(score);
    await output.WriteLineAsync(JsonSerializer.Serialize(new { post.Id, post.Culture, proposal, score, issues = outcome?.Issues }, JsonSerializerOptions.Web));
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

internal sealed record EvalReference(string MetaTitle, string MetaDescription, string[] Keywords);

internal sealed record Score(string Culture, bool Schema, bool Lengths, double KeywordF1, double Seconds, long Tokens, string? Error)
{
    public static Score Of(EvalPost post, JsonElement? proposal, bool valid, TimeSpan elapsed, UsageTally usage, string? error)
    {
        var title = Text(proposal, "metaTitle");
        var description = Text(proposal, "metaDescription");
        var keywords = proposal is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("keywords", out var k) && k.ValueKind == JsonValueKind.Array
            ? k.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToArray()
            : [];
        var lengths = title.Length is >= 20 and <= 60 && description.Length is >= 70 and <= 160;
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
/// A newsroom article field as DynamicFields would publish it (the main values and the seo group), and its check:
/// required, types, maxLength and maxItems, with DynamicFields' issue paths (/content/{key}).
/// </summary>
internal sealed class EvalCatalog : IFieldCatalog
{
    public const string FieldKey = "news-article";

    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "headline": { "type": "string", "title": "Headline", "x-group": "main" },
            "body": { "type": "string", "title": "Body", "x-group": "main" },
            "metaTitle": { "type": "string", "title": "Meta title", "description": "The title in search results.", "maxLength": 60, "x-group": "seo" },
            "metaDescription": { "type": "string", "title": "Meta description", "description": "The summary in search results and shares.", "maxLength": 160, "x-group": "seo" },
            "keywords": { "type": "array", "title": "Keywords", "items": { "type": "string", "maxLength": 40 }, "maxItems": 8, "x-group": "seo" }
          },
          "required": ["headline"]
        }
        """).RootElement;

    public Task<JsonElement?> ContentSchemaAsync(string fieldKey, int version, CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult<JsonElement?>(Schema);

    public Task<IReadOnlyList<FieldIssue>> ValidateAsync(string fieldKey, int version, JsonElement content, JsonElement style,
        CallerCredentials caller, CancellationToken ct)
    {
        var issues = new List<FieldIssue>();
        var properties = Schema.GetProperty("properties");
        foreach (var key in new[] { "metaTitle", "metaDescription", "keywords" })
        {
            var rule = properties.GetProperty(key);
            if (!content.TryGetProperty(key, out var value)) { issues.Add(new($"/content/{key}", "Required.")); continue; }
            if (rule.GetProperty("type").GetString() == "string")
            {
                if (value.ValueKind != JsonValueKind.String) issues.Add(new($"/content/{key}", "Must be text."));
                else if (value.GetString()!.Length > rule.GetProperty("maxLength").GetInt32())
                    issues.Add(new($"/content/{key}", $"At most {rule.GetProperty("maxLength").GetInt32()} characters (it has {value.GetString()!.Length})."));
                else if (string.IsNullOrWhiteSpace(value.GetString())) issues.Add(new($"/content/{key}", "Must not be empty."));
            }
            else if (value.ValueKind != JsonValueKind.Array) issues.Add(new($"/content/{key}", "Must be a list."));
            else
            {
                if (value.GetArrayLength() > rule.GetProperty("maxItems").GetInt32()) issues.Add(new($"/content/{key}", "At most 8 keywords."));
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || item.GetString()!.Length is 0 or > 40)
                        issues.Add(new($"/content/{key}/{index}", "A keyword is 1 to 40 characters."));
                    index++;
                }
            }
        }
        return Task.FromResult<IReadOnlyList<FieldIssue>>(issues);
    }
}

internal sealed class NoOutput : IJobOutput
{
    public void Append(string text) { }
}

internal sealed record Args(string Endpoint, string Model, string? Culture, int? Limit, double MinSchema)
{
    public static Args Parse(string[] args)
    {
        string? Value(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        return new Args(
            Value("--endpoint") ?? Environment.GetEnvironmentVariable("OLLAMA_ENDPOINT") ?? "http://localhost:11434",
            Value("--model") ?? "qwen3:8b",
            Value("--culture"),
            int.TryParse(Value("--limit"), out var limit) ? limit : null,
            double.TryParse(Value("--min-schema"), CultureInfo.InvariantCulture, out var min) ? min : 0);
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
