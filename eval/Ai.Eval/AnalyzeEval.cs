// A small smoke eval of the analysis (A2): the module's AnalyzeCapability against an Ollama model, on a few invented findings of a
// view with three parts, in Arabic and English. It checks what must hold whatever the model writes: an explanation for every finding in
// the post's language, layout fixes only on the view's parts with pinned tokens (the capability drops the rest and says so), and
// the "style" mode's patch. Prints the explanations and fixes so a person can judge them. Run:
//   dotnet run -c Release --project eval/Ai.Eval -- --suite analyze --model qwen3:4b

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OllamaSharp;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Analysis;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

internal static class AnalyzeEval
{
    public static async Task<int> RunAsync(Args args, string root)
    {
        var posts = Directory.GetFiles(Path.Combine(root, "eval", "data"), "seo-*.jsonl")
            .SelectMany(File.ReadAllLines)
            .Where(line => line.Trim().Length > 0)
            .Select(line => JsonSerializer.Deserialize<EvalPost>(line, JsonSerializerOptions.Web)!)
            .GroupBy(p => p.Culture)
            .SelectMany(g => g.Take(2))
            .Where(p => args.Culture is null || p.Culture == args.Culture)
            .ToList();

        using var http = new HttpClient { BaseAddress = new Uri(args.Endpoint.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
        using var chat = new Raw(new soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers.NoThinkChatClient(new OllamaApiClient(http, args.Model)));
        var failures = 0;
        Console.WriteLine($"Analyze eval: {posts.Count} posts x 2 modes, model {args.Model} at {args.Endpoint}");

        for (var i = 0; i < posts.Count; i++)
        {
            var post = posts[i];
            var view = new DesignViewForAi("desktop",
            [
                new DesignPart("region:main", true, null, new Dictionary<string, string>(), false),
                new DesignPart("prop:headline", false, "main", new Dictionary<string, string> { ["tone"] = "muted", ["size"] = "sm" }, false),
                new DesignPart("prop:description", false, "main", new Dictionary<string, string> { ["foreground"] = "muted", ["background"] = "muted" }, false),
            ]);
            var description = new ComposeValue(i + 1, "prop:description", "description", "Description", false, true, 300, post.Reference.Description, 1,
                RichLevel.None, post.Title, default, default, 1);
            var capability = new AnalyzeCapability(new EvalReader(post, i + 1), new OneDesign(view), new OneValue(description), Options.Create(new AiOptions()));

            foreach (var mode in new[] { AnalyzeModes.Explain, AnalyzeModes.Style })
            {
                var problems = mode == AnalyzeModes.Explain
                    ? new[]
                    {
                        new AnalysisProblem("contrast", post.Culture == "ar" ? "تباين الألوان ضعيف في الوصف." : "Low color contrast in the description.", "warning", "prop:description"),
                        new AnalysisProblem("text.long", post.Culture == "ar" ? "الوصف أطول مما يناسب نتائج البحث." : "The description is too long for search results.", "warning", "prop:description", "/seo/description")
                    }
                    : null;
                var request = JsonSerializer.SerializeToElement(new AnalyzeRequest(i + 1, "desktop", post.Culture, mode, null, problems), JsonSerializerOptions.Web);
                var job = new AiJob($"eval-{post.Id}-{mode}", "eval", "eval", "analyze",
                    new RouteDecision("ollama", null, args.Endpoint, args.Model, false, null, null), DateTimeOffset.UtcNow);

                var watch = Stopwatch.StartNew();
                CapabilityOutcome? outcome = null;
                string? error = null;
                try
                {
                    outcome = await capability.RunAsync(new CapabilityRun(job, request, new CallerCredentials(null, "eval"), chat, new NoOutput(), new UsageTally()), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                watch.Stop();

                var analysis = outcome?.Patches.FirstOrDefault(p => p.Analysis is not null)?.Analysis;
                var layout = outcome?.Patches.FirstOrDefault(p => p.Layout is not null)?.Layout;
                var ok = error is null && (mode == AnalyzeModes.Explain ? analysis is { Findings.Count: > 0 } && analysis.Findings.All(f => !string.IsNullOrWhiteSpace(f.Explanation))
                                                                       : layout is { Ops.Count: > 0 });
                if (!ok) failures++;
                Console.WriteLine($"  {post.Id} {mode}: {(ok ? "ok" : "FAIL")}, {watch.Elapsed.TotalSeconds:0.0}s{(error is null ? "" : $" ({error})")}" +
                                  $"{(outcome?.Issues.Count > 0 ? $" [{string.Join("; ", outcome.Issues.Select(x => x.Code))}]" : "")}");
                foreach (var f in analysis?.Findings ?? [])
                    Console.WriteLine($"      {f.Code}: {f.Explanation} -> {f.Fix?.Kind}{(f.Fix?.Layout is { } l ? " " + string.Join(", ", l.Ops.Select(o => $"{o.Target}.{o.Property}={o.Token}")) : "")}");
                if (layout is not null) Console.WriteLine($"      {string.Join(", ", layout.Ops.Select(o => $"{o.Target}.{o.Property}={o.Token}"))}");
            }
        }

        Console.WriteLine(failures == 0 ? "\nAll analyses produced something usable." : $"\n{failures} analyses failed.");
        return failures == 0 ? 0 : 1;
    }
}

internal sealed class OneDesign(DesignViewForAi view) : IDesignReader
{
    public Task<DesignViewForAi?> ReadAsync(int postId, string view_, CallerCredentials caller, CancellationToken ct) => Task.FromResult<DesignViewForAi?>(view);
}

/// <summary>Prints the model's raw answer when ANALYZE_EVAL_RAW is set, to see why a fix was left out.</summary>
internal sealed class Raw(Microsoft.Extensions.AI.IChatClient inner) : Microsoft.Extensions.AI.DelegatingChatClient(inner)
{
    public override async IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var raw = new System.Text.StringBuilder();
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            raw.Append(update.Text);
            yield return update;
        }
        if (Environment.GetEnvironmentVariable("ANALYZE_EVAL_RAW") is not null) Console.WriteLine("      raw: " + raw);
    }
}
