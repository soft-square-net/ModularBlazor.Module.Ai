// The compose eval of Module.Ai (A2: streaming compose and rephrase). For every post in eval/data/seo-*.jsonl it runs the
// module's ComposeCapability (the same prompt, think filter and cleaning as in production) twice against an Ollama model:
//   compose   an empty plain-text description for the post (at most 300 characters), in the post's language;
//   rephrase  the post's reference description, in a shorter style.
// Scores, per run:
//   ok        a text proposal came back and no issue was raised (an answer over the limit is an issue);
//   language  the text is in the post's language (Arabic script for ar, Latin for en);
//   clean     no reasoning block, markup, code fence or surrounding quotes;
//   fits      at most 300 characters;
//   changed   (rephrase) the text differs from the one it was given;
//   first s   seconds until the first piece of text reached the job's output; total s: seconds for the whole run.
// Nothing is grounded here (no Search): the passages come from the posts themselves in production.
// Writes every text and score to eval/results/compose-{model}-{time}.jsonl and prints the summary per language and mode.
//
//   dotnet run -c Release --project eval/Ai.Eval -- --suite compose --model qwen3:4b [--culture ar|en] [--limit 10] [--min-schema 0.9]
// Exit code 1 when the share of ok runs is below --min-schema (default 0: report only).

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OllamaSharp;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

internal static class ComposeEval
{
    public static async Task<int> RunAsync(Args args, string root)
    {
        var posts = Directory.GetFiles(Path.Combine(root, "eval", "data"), "seo-*.jsonl")
            .SelectMany(File.ReadAllLines)
            .Where(line => line.Trim().Length > 0)
            .Select(line => JsonSerializer.Deserialize<EvalPost>(line, JsonSerializerOptions.Web)!)
            .Where(p => args.Culture is null || p.Culture == args.Culture)
            .GroupBy(p => p.Culture)
            .SelectMany(g => args.Limit is { } limit ? g.Take(limit) : g)
            .ToList();

        Console.WriteLine($"Compose eval: {posts.Count} posts x 3 modes (compose, rephrase, rich), model {args.Model} at {args.Endpoint}");
        var resultsDir = Directory.CreateDirectory(Path.Combine(root, "eval", "results")).FullName;
        var resultsFile = Path.Combine(resultsDir, $"compose-{Safe(args.Model)}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl");
        using var http = new HttpClient { BaseAddress = new Uri(args.Endpoint.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
        using var chat = new soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers.NoThinkChatClient(new OllamaApiClient(http, args.Model));
        await using var output = new StreamWriter(resultsFile, append: false, Encoding.UTF8);
        var scores = new List<ComposeScore>();

        for (var i = 0; i < posts.Count; i++)
        {
            var post = posts[i];
            foreach (var mode in new[] { TextModes.Compose, TextModes.Rephrase, "rich" })
            {
                // "rich": compose the body as rich text for a caller with content.richtext.basic.
                var rich = mode == "rich";
                var current = mode == TextModes.Rephrase ? post.Reference.Description : "";
                var value = rich
                    ? new ComposeValue(i + 1, "prop:body", "body", "Body", true, true, null, "", 1, RichLevel.Basic, post.Title, default, default, 1)
                    : new ComposeValue(i + 1, "prop:description", "description", "Description", false, true, EvalCatalog.MaxDescription,
                        current, 1, RichLevel.None, post.Title, default, default, 1);
                var capability = new ComposeCapability(new EvalReader(post, i + 1), new OneValue(value), new NoGrounding(), Options.Create(new AiOptions()));
                var job = new AiJob($"eval-{post.Id}-{mode}", "eval", "eval", "compose",
                    new RouteDecision("ollama", null, args.Endpoint, args.Model, false, null, null), DateTimeOffset.UtcNow);
                var request = JsonSerializer.SerializeToElement(new ComposeRequest(i + 1, rich ? "prop:body" : "prop:description", rich ? "body" : "description", rich ? TextModes.Compose : mode, post.Culture,
                    mode == TextModes.Rephrase ? "shorter" : null, null), JsonSerializerOptions.Web);
                var usage = new UsageTally();
                var stream = new TimedOutput();

                var watch = Stopwatch.StartNew();
                stream.Start = watch;
                CapabilityOutcome? outcome = null;
                string? error = null;
                try
                {
                    outcome = await capability.RunAsync(new CapabilityRun(job, request, new CallerCredentials(null, "eval"), chat, stream, usage), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                watch.Stop();

                var text = outcome?.Patches.FirstOrDefault(p => p.Text is not null)?.Text?.Text;
                var score = ComposeScore.Of(post.Culture, mode, text, current, outcome is { Issues.Count: 0 } && text is not null, stream.FirstSeconds, watch.Elapsed.TotalSeconds, error);
                scores.Add(score);
                await output.WriteLineAsync(JsonSerializer.Serialize(new { post.Id, post.Culture, mode, text, issues = outcome?.Issues, score }, JsonSerializerOptions.Web));
                Console.WriteLine($"  {post.Id} {mode}: {(score.Ok ? "ok" : "FAIL")}, language {(score.Language ? "ok" : "no")}, clean {(score.Clean ? "ok" : "no")}, " +
                                  $"first {score.FirstSeconds:0.0}s, total {score.Seconds:0.0}s{(error is null ? "" : $" ({error})")}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{"group",-14} {"runs",5} {"ok",5} {"lang",5} {"clean",6} {"fits",5} {"changed",8} {"first p50",10} {"first p95",10} {"total p95",10}");
        foreach (var group in scores.GroupBy(s => $"{s.Culture} {s.Mode}").OrderBy(g => g.Key).Append(scores.GroupBy(_ => "all").Single()))
        {
            var list = group.ToList();
            var first = list.Select(s => s.FirstSeconds).Order().ToList();
            var total = list.Select(s => s.Seconds).Order().ToList();
            var rephrases = list.Where(s => s.Mode == TextModes.Rephrase).ToList();
            Console.WriteLine($"{group.Key,-14} {list.Count,5} {Rate(list, s => s.Ok),5:P0} {Rate(list, s => s.Language),5:P0} {Rate(list, s => s.Clean),6:P0} " +
                              $"{Rate(list, s => s.Fits),5:P0} {(rephrases.Count == 0 ? "-" : Rate(rephrases, s => s.Changed).ToString("P0")),8} " +
                              $"{Percentile(first, 0.5),10:0.0} {Percentile(first, 0.95),10:0.0} {Percentile(total, 0.95),10:0.0}");
        }

        Console.WriteLine($"\nTexts and scores: {resultsFile}");
        return Rate(scores, s => s.Ok) < args.MinSchema ? 1 : 0;
    }

    private static double Rate(IReadOnlyCollection<ComposeScore> scores, Func<ComposeScore, bool> passed) => scores.Count == 0 ? 0 : scores.Count(passed) / (double)scores.Count;

    private static double Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));
}

internal sealed record ComposeScore(string Culture, string Mode, bool Ok, bool Language, bool Clean, bool Fits, bool Changed, double FirstSeconds, double Seconds, string? Error)
{
    public static ComposeScore Of(string culture, string mode, string? text, string current, bool ok, double first, double seconds, string? error)
    {
        var rich = mode == "rich";
        text ??= "";
        var letters = text.Count(char.IsLetter);
        var arabic = text.Count(c => c is >= '؀' and <= 'ۿ');
        var inLanguage = letters > 0 && (culture == "ar" ? arabic / (double)letters >= 0.6 : arabic == 0);
        var clean = text.Length > 0 && !text.Contains("<think", StringComparison.OrdinalIgnoreCase) && (rich ? OnlyBasicTags(text) : !text.Contains('<')) && !text.Contains("```") &&
                    !text.Contains("**") && !text.TrimStart().StartsWith('"') && !text.TrimStart().StartsWith('«');
        return new ComposeScore(culture, mode, ok, inLanguage, clean, text.Length is > 0 && (rich || text.Length <= EvalCatalog.MaxDescription),
            mode != TextModes.Rephrase || !string.Equals(text.Trim(), current.Trim(), StringComparison.Ordinal), first, seconds, error);
    }

    private static bool OnlyBasicTags(string html) =>
        System.Text.RegularExpressions.Regex.Matches(html, "</?([a-zA-Z0-9]+)").All(m => m.Groups[1].Value.ToLowerInvariant() is "p" or "br" or "strong" or "b" or "em" or "i" or "u");
}

/// <summary>The job's output, timing the first piece of text.</summary>
internal sealed class TimedOutput : IJobOutput
{
    public Stopwatch? Start { get; set; }
    public double FirstSeconds { get; private set; }

    public void Append(string text)
    {
        if (FirstSeconds == 0 && Start is not null) FirstSeconds = Start.Elapsed.TotalSeconds;
    }
}

/// <summary>The one value the eval writes: nothing is read from or saved to Content.</summary>
internal sealed class OneValue(ComposeValue value) : IComposeValues
{
    public Task<ComposeTargets> ReadAsync(int postId, string part, string? key, CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult(new ComposeTargets([value]));

    public Task<ComposeSaved> SaveAsync(ComposeValue value, string text, CallerCredentials caller, CancellationToken ct) =>
        throw new NotSupportedException("The eval never saves.");
}

internal sealed class NoGrounding : IGroundingSource
{
    public Task<IReadOnlyList<GroundingPassage>> PassagesAsync(GroundingQuery query, CallerCredentials caller, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<GroundingPassage>>([]);
}
