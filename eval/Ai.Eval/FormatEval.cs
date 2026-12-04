// The format eval of Module.Ai (the Personalized Formatter's "Create", F2). For every case in eval/data/formats/
// cases.jsonl it runs FormatCapability.CreateAsync (the same prompt, schema, safe fixes, checks and repair round as in
// production) against an Ollama model, for a starter post kind as DynamicFields publishes it (eval/data/formats/kinds/
// {kind}.json, the field snapshot of GET /fields/{key}/versions/{n}) with its Standard page display as the example,
// then checks the tree with the module's copy of DynamicFields' display rules (the SEO roles as errors):
//   valid     the final tree passes (what Apply would send to DynamicFields);
//   model     the model's tree passed after the safe fixes and at most one repair (body shown), before roles or body were added;
//   first     it passed on the first answer (no repair);
//   body      the final tree shows the body (a children node);
//   new       it differs from the example it was shown;
//   latency   seconds per case (p50, p95).
// Writes every tree and score to eval/results/formats-{model}-{time}.jsonl and prints the summary per language.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OllamaSharp;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

internal static class FormatEval
{
    public static async Task<int> RunAsync(Args args, string root)
    {
        var dir = Path.Combine(root, "eval", "data", "formats");
        var kinds = Directory.GetFiles(Path.Combine(dir, "kinds"), "*.json")
            .Select(f => KindShape.FromSnapshot(JsonDocument.Parse(File.ReadAllText(f)).RootElement))
            .ToDictionary(k => k.Key, StringComparer.Ordinal);
        var cases = File.ReadAllLines(Path.Combine(dir, "cases.jsonl"))
            .Where(l => l.Trim().Length > 0)
            .Select(l => JsonSerializer.Deserialize<FormatCase>(l, JsonSerializerOptions.Web)!)
            .Where(c => args.Culture is null || c.Culture == args.Culture)
            .GroupBy(c => c.Culture)
            .SelectMany(g => args.Limit is { } limit ? g.Take(limit) : g)
            .ToList();

        Console.WriteLine($"Format eval: {cases.Count} cases over {kinds.Count} post kinds, model {args.Model} at {args.Endpoint}");
        var resultsDir = Directory.CreateDirectory(Path.Combine(root, "eval", "results")).FullName;
        var resultsFile = Path.Combine(resultsDir, $"formats-{Safe(args.Model)}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl");
        using var http = new HttpClient { BaseAddress = new Uri(args.Endpoint.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
        using var chat = new OllamaApiClient(http, args.Model);
        await using var output = new StreamWriter(resultsFile, append: false, Encoding.UTF8);
        var scores = new List<FormatScore>();

        foreach (var c in cases)
        {
            if (!kinds.TryGetValue(c.Kind, out var kind))
            {
                Console.WriteLine($"  {c.Id}: no kind '{c.Kind}' in {dir}/kinds; skipped");
                continue;
            }
            var features = new PostFeatures(kind.Key, null, c.Words, c.Images, c.Videos, c.Audio, c.Galleries, c.Quotes, c.Sections, c.Culture);
            var context = new FormatContext(kind, features, c.Culture, c.Device);
            var standard = StandardExample(kind);
            var examples = new[] { new FormatExample("full", new Dictionary<string, string> { ["en"] = "Standard", ["ar"] = "قياسي" }, standard, ExampleSources.Published) };
            var job = new AiJob($"eval-{c.Id}", "eval", "eval", "format",
                new RouteDecision("ollama", null, args.Endpoint, args.Model, false, null, null), DateTimeOffset.UtcNow);
            var usage = new UsageTally();
            var run = new CapabilityRun(job, default, new CallerCredentials(null, "eval"), chat, new NoOutput(), usage);

            var watch = Stopwatch.StartNew();
            FormatCapability.Created? created = null;
            string? error = null;
            try
            {
                created = await FormatCapability.CreateAsync(run, context, examples, ["full"], c.Name, CancellationToken.None);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            watch.Stop();

            var trees = created?.Tree is { } tree ? new JsonObject { ["default"] = tree.DeepClone() } : null;
            var issues = trees is null ? [] : DisplayTreeCheck.Check(kind, "full-eval", trees).Where(i => !i.Warning).ToList();
            var score = new FormatScore(c.Culture,
                Valid: trees is not null && issues.Count == 0,
                Model: created?.PassedBeforeRoles == true,
                First: created is { PassedBeforeRoles: true, Repairs: 0 },
                Body: created?.Tree is { } t1 && HasChildren(t1),
                New: created?.Tree is { } t2 && !JsonNode.DeepEquals(t2, standard["default"]),
                Nodes: created?.Tree is { } t3 ? DisplayTreeCheck.Count(t3) : 0,
                Seconds: watch.Elapsed.TotalSeconds,
                Tokens: usage.InputTokens + usage.OutputTokens,
                Error: error);
            scores.Add(score);
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                c.Id, c.Culture, c.Kind, created?.Name, created?.Title, created?.Reasons, created?.Fixes, created?.Repairs,
                tree = created?.Tree, issues, score
            }, JsonSerializerOptions.Web));
            Console.WriteLine($"  {c.Id}: valid {(score.Valid ? "ok" : "FAIL")}, model {(score.Model ? "ok" : "no")}{(score.First ? " (first)" : "")}, " +
                              $"{score.Nodes} nodes, {score.Seconds:0.0}s{(error is null ? "" : $" ({error})")}" +
                              $"{(issues.Count == 0 ? "" : $" [{string.Join("; ", issues.Take(2))}]")}");
        }

        Console.WriteLine();
        Console.WriteLine($"{"culture",-8} {"cases",5} {"valid",6} {"model",6} {"first",6} {"body",5} {"new",5} {"nodes",6} {"p50 s",6} {"p95 s",6} {"tokens",8}");
        var groups = scores.GroupBy(s => s.Culture).Select(g => (Key: g.Key, List: g.ToList())).ToList();
        groups.Add(("all", scores));
        foreach (var (key, list) in groups)
        {
            if (list.Count == 0) continue;
            var seconds = list.Select(s => s.Seconds).Order().ToList();
            Console.WriteLine($"{key,-8} {list.Count,5} {Rate(list, s => s.Valid),6:P0} {Rate(list, s => s.Model),6:P0} {Rate(list, s => s.First),6:P0} " +
                              $"{Rate(list, s => s.Body),5:P0} {Rate(list, s => s.New),5:P0} {list.Average(s => s.Nodes),6:0.0} " +
                              $"{Percentile(seconds, 0.5),6:0.0} {Percentile(seconds, 0.95),6:0.0} {list.Sum(s => s.Tokens),8}");
        }

        Console.WriteLine($"\nTrees and scores: {resultsFile}");
        return Rate(scores, s => s.Valid) < args.MinSchema ? 1 : 0;
    }

    /// <summary>
    /// The kind's Standard page as a tenant's <c>full</c> display would have it (the starter library's arrangement): the
    /// head (section, title, summary, byline and dates), the lead image, the body, the keywords.
    /// </summary>
    public static JsonObject StandardExample(KindShape kind)
    {
        JsonObject V(string id, string property, string shownAs, JsonObject? tokens = null, string? ifHas = null)
        {
            var node = new JsonObject { ["id"] = id, ["kind"] = "value", ["property"] = property, ["as"] = shownAs };
            if (tokens is not null) node["tokens"] = tokens;
            if (ifHas is not null) node["if"] = new JsonObject { ["has-value"] = ifHas };
            return node;
        }

        var page = new JsonArray();
        bool Has(string key) => kind.Property(key) is not null;
        if (Has("section")) page.Add(V("section", "section", kind.Property("section")!.Kind is "Keyword" or "Term" ? "chips" : "text", new JsonObject { ["tone"] = "accent", ["size"] = "sm" }, "section"));
        if (Has("headline")) page.Add(V("title", "headline", "heading", new JsonObject { ["size"] = "xl" }));
        if (Has("description")) page.Add(V("summary", "description", "text", new JsonObject { ["size"] = "lg", ["tone"] = "muted" }));
        var meta = new JsonArray();
        if (Has("author")) meta.Add(V("byline", "author", DisplayModel.AsFor[kind.Property("author")!.Kind][0]));
        if (Has("datePublished")) meta.Add(V("published", "datePublished", "date"));
        if (Has("dateModified")) meta.Add(V("modified", "dateModified", "date", ifHas: "dateModified"));
        if (meta.Count > 0) page.Add(new JsonObject { ["id"] = "meta", ["kind"] = "row", ["tokens"] = new JsonObject { ["spacing"] = "sm", ["tone"] = "muted", ["size"] = "sm" }, ["children"] = meta });
        if (Has("image")) page.Add(V("lead", "image", "image", new JsonObject { ["width"] = "wide" }));
        if (kind.Children.Count > 0) page.Add(new JsonObject { ["id"] = "body", ["kind"] = "children", ["default"] = "default" });
        if (Has("keywords")) page.Add(V("keywords", "keywords", "tags", ifHas: "keywords"));
        return new JsonObject { ["default"] = new JsonObject { ["id"] = "page", ["kind"] = "stack", ["tokens"] = new JsonObject { ["spacing"] = "md" }, ["children"] = page } };
    }

    private static bool HasChildren(JsonObject node) =>
        node["kind"]?.GetValue<string>() == "children" || ((node["children"] as JsonArray)?.OfType<JsonObject>().Any(HasChildren) ?? false);

    private static double Rate(IReadOnlyCollection<FormatScore> scores, Func<FormatScore, bool> passed) =>
        scores.Count == 0 ? 0 : scores.Count(passed) / (double)scores.Count;

    private static double Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));
}

/// <summary>One case: a post kind, the language, the post's features, an optional device and name.</summary>
internal sealed record FormatCase(string Id, string Culture, string Kind, int Words, int Images, int Videos, int Audio, int Galleries,
    int Quotes, int Sections, string? Device = null, string? Name = null);

internal sealed record FormatScore(string Culture, bool Valid, bool Model, bool First, bool Body, bool New, int Nodes, double Seconds, long Tokens, string? Error);
