// ModularBlazor.Ai.Training: the operator's side of Module.Ai's opt-in fine-tuning (A6). See training/README.md.
//
//   ModularBlazor.Ai.Training <command> --api https://gateway --tenant acme [options]     (token: env AI_TRAINING_TOKEN, ai.train)
//
//   status                                   the window, the tenant's consent, what could be trained
//   prepare  --dataset 7 --out work/acme-v7  manifest + pairs (hash checked) -> train.jsonl in the module's SEO prompt
//   train    --work DIR --hf-model ID --base-model qwen3:4b [--export gguf|adapter] [--run] [--ignore-window]
//            dry run unless --run; with --run only inside the off-hours window and with consent
//   publish  --work DIR --serving-name NAME [--run]   writes the Modelfile; with --run calls `ollama create`
//   register --work DIR --serving-name NAME           POST /training/adapters (a candidate; serves nobody)
//   report   --adapter 3 --file baseline.json         POST /training/adapters/3/eval (from eval/Ai.Eval --report)
//   gate     --adapter 3                              the gate's verdict
//
// Shared adapters (contributing tenants only; one token per tenant in env AI_TRAINING_TOKEN_<TENANT>, no --tenant):
//   prepare-shared  --tenants acme,globex --capability seo --out work/shared-seo
//                   each tenant must contribute now; its newest contribute dataset (hash checked) -> one train.jsonl
//   register-shared --work DIR --base-model qwen3:4b [--serving-name NAME]
//                   registers the candidate in every source tenant, naming all sources by content hash only
//   sync-shared     --work DIR                        finds sources that withdrew and reports them to the others
//                   (their shared adapters get a retire-by deadline; prepare-shared again without them)
//
// Promotion, rollout and rollback are the tenant admin's (ai.configure), not this tool's.

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModularBlazor.Ai.Training;

var command = args.FirstOrDefault() ?? "help";
string? Value(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
bool Flag(string name) => args.Contains(name);
string Need(string name) => Value(name) ?? throw new ArgumentException($"{name} is required.");

if (command is "help" or "--help" or "-h")
{
    Console.WriteLine("Commands: status, prepare, train, publish, register, report, gate, prepare-shared, register-shared, sync-shared. See training/README.md.");
    return 0;
}

try
{
    switch (command)
    {
        case "status":
            Console.WriteLine(await Api().GetStringAsync("training/status"));
            return 0;

        case "prepare":
        {
            var api = Api();
            var id = int.Parse(Need("--dataset"));
            var output = Need("--out");
            var manifest = JsonNode.Parse(await api.GetStringAsync($"training/datasets/{id}/manifest"))!.AsObject();
            var data = await api.GetStringAsync($"training/datasets/{id}/data");
            var hash = manifest["contentHash"]!.GetValue<string>();
            if (!TrainingSteps.HashMatches(data, hash)) throw new InvalidDataException("The pairs do not match the manifest's hash: nothing was written.");
            var schema = Value("--schema") is { } file ? JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject() : TrainingSteps.StarterSeoSchema;
            var capability = manifest["capability"]!.GetValue<string>();
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "train.jsonl"),
                TrainingSteps.ChatExamples(data, capability, schema, int.TryParse(Value("--max-context"), out var max) ? max : 6000));
            await File.WriteAllTextAsync(Path.Combine(output, "manifest.json"), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            await File.WriteAllTextAsync(Path.Combine(output, "work.json"), JsonSerializer.Serialize(new
            {
                datasetId = id, version = manifest["version"]!.GetValue<int>(), capability, contentHash = hash, tenant = Need("--tenant")
            }));
            // The pairs themselves are not kept: train.jsonl is all the trainer needs. The work folder holds tenant data; delete it after.
            Console.WriteLine($"{manifest["records"]} examples -> {Path.Combine(output, "train.jsonl")}");
            return 0;
        }

        case "train":
        {
            var work = Need("--work");
            string? refusal;
            if (await ReadSourcesAsync(work) is { } shared)
            {
                // A shared run: every source must still contribute, and every source's window be open.
                var (allContribute, allOpen) = (true, true);
                foreach (var source in shared)
                {
                    var s = JsonNode.Parse(await Api(source.Tenant).GetStringAsync("training/status"))!;
                    allContribute &= s["consent"]!.GetValue<string>() == "contribute";
                    allOpen &= s["windowOpen"]!.GetValue<bool>();
                }

                refusal = allContribute || !Flag("--run")
                    ? TrainingSteps.MayTrain(Flag("--run"), allOpen, "contribute", Flag("--ignore-window"))
                    : "a source no longer contributes: run sync-shared, then prepare-shared without it";
            }
            else
            {
                var status = JsonNode.Parse(await Api().GetStringAsync("training/status"))!;
                refusal = TrainingSteps.MayTrain(Flag("--run"), status["windowOpen"]!.GetValue<bool>(), status["consent"]!.GetValue<string>(), Flag("--ignore-window"));
            }

            var export = Value("--export") ?? "gguf";
            var script = Path.Combine(AppContext.BaseDirectory, "qlora", "train_qlora.py");
            var python = Value("--python") ?? "python";
            var arguments = new[] { script, "--data", Path.Combine(work, "train.jsonl"), "--model", Need("--hf-model"), "--out", Path.Combine(work, "out"), "--export", export }
                .Concat(Value("--epochs") is { } e ? ["--epochs", e] : []).ToArray();
            Console.WriteLine($"{python} {string.Join(' ', arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
            if (refusal is not null) { Console.WriteLine($"Not training: {refusal}."); return refusal.StartsWith("dry run") ? 0 : 2; }
            var process = Process.Start(new ProcessStartInfo(python, arguments) { UseShellExecute = false })!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }

        case "publish":
        {
            var work = Need("--work");
            var name = Need("--serving-name");
            var baseModel = Need("--base-model");
            var outDir = Path.Combine(work, "out");
            var gguf = Directory.Exists(outDir) ? Directory.GetFiles(outDir, "*.gguf").OrderBy(f => f).LastOrDefault() : null;
            var adapter = Path.Combine(outDir, "adapter");
            string? baseModelfile = null;
            if (gguf is not null) baseModelfile = await RunAsync("ollama", ["show", baseModel, "--modelfile"], capture: true);
            var modelfile = TrainingSteps.Modelfile(baseModel, baseModelfile, gguf, gguf is null && Directory.Exists(adapter) ? adapter : null);
            var path = Path.Combine(outDir, "Modelfile");
            Directory.CreateDirectory(outDir);
            await File.WriteAllTextAsync(path, modelfile);
            Console.WriteLine($"ollama create {name} -f {path}");
            if (!Flag("--run")) { Console.WriteLine("Not created: add --run (it loads the model into the serving Ollama)."); return 0; }
            await RunAsync("ollama", ["create", name, "-f", path]);
            return 0;
        }

        case "register":
        {
            var work = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Need("--work"), "work.json")))!;
            var response = await Api().PostAsJsonAsync("training/adapters", new
            {
                capability = work["capability"]!.GetValue<string>(), datasetId = work["datasetId"]!.GetValue<int>(),
                baseModel = Need("--base-model"), servingModel = Need("--serving-name"), datasetHash = work["contentHash"]!.GetValue<string>()
            });
            Console.WriteLine($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            return response.IsSuccessStatusCode ? 0 : 1;
        }

        case "report":
        {
            var report = TrainingSteps.ReadReport(await File.ReadAllTextAsync(Need("--file")));
            var response = await Api().PostAsJsonAsync($"training/adapters/{int.Parse(Need("--adapter"))}/eval", report, JsonSerializerOptions.Web);
            Console.WriteLine($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            return response.IsSuccessStatusCode ? 0 : 1;
        }

        case "gate":
            Console.WriteLine(await Api().GetStringAsync($"training/adapters/{int.Parse(Need("--adapter"))}/gate"));
            return 0;

        case "prepare-shared":
        {
            var tenants = Need("--tenants").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
            if (tenants.Count < 2) throw new ArgumentException("A shared adapter needs at least two contributing tenants.");
            var capability = Need("--capability");
            var output = Need("--out");
            var schema = Value("--schema") is { } file ? JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject() : TrainingSteps.StarterSeoSchema;
            var max = int.TryParse(Value("--max-context"), out var m) ? m : 6000;
            var sources = new List<SharedSource>();
            var examples = new System.Text.StringBuilder();
            foreach (var tenant in tenants)
            {
                var api = Api(tenant);
                var status = JsonNode.Parse(await api.GetStringAsync("training/status"))!;
                if (status["consent"]!.GetValue<string>() != "contribute")
                    throw new ArgumentException($"'{tenant}' does not contribute to shared training: it is left out only by removing it from --tenants.");
                var list = JsonNode.Parse(await api.GetStringAsync($"training/datasets?capability={Uri.EscapeDataString(capability)}"))!.AsArray();
                var latest = TrainingSteps.LatestContribute(list) ?? throw new ArgumentException($"'{tenant}' has no contribute-level {capability} dataset: its admin makes one first.");
                var id = latest["id"]!.GetValue<int>();
                var hash = latest["contentHash"]!.GetValue<string>();
                var data = await api.GetStringAsync($"training/datasets/{id}/data");
                if (!TrainingSteps.HashMatches(data, hash)) throw new InvalidDataException($"The pairs of '{tenant}' do not match their hash: nothing was written.");
                examples.Append(TrainingSteps.ChatExamples(data, capability, schema, max));
                sources.Add(new SharedSource(tenant, id, latest["version"]!.GetValue<int>(), hash.ToLowerInvariant()));
                Console.WriteLine($"{tenant}: dataset v{latest["version"]}, {latest["recordCount"]} pairs");
            }

            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "train.jsonl"), examples.ToString());
            await File.WriteAllTextAsync(Path.Combine(output, "sources.json"), JsonSerializer.Serialize(new { capability, sources }, JsonSerializerOptions.Web));
            // The work folder holds several tenants' data; delete it after the run. sources.json stays with the adapter's records.
            Console.WriteLine($"{sources.Count} contributors -> {Path.Combine(output, "train.jsonl")}");
            return 0;
        }

        case "register-shared":
        {
            var work = Need("--work");
            var sources = await ReadSourcesAsync(work) ?? throw new ArgumentException("No sources.json in the work folder: run prepare-shared.");
            var capability = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(work, "sources.json")))!["capability"]!.GetValue<string>();
            var baseModel = Need("--base-model");
            var hashes = sources.Select(s => s.ContentHash).ToList();
            var name = Value("--serving-name") ?? TrainingSteps.SharedServingName(baseModel, capability, hashes);
            var failed = 0;
            foreach (var source in sources)
            {
                var response = await Api(source.Tenant).PostAsJsonAsync("training/adapters", new
                {
                    capability, datasetId = source.DatasetId, baseModel, servingModel = name, datasetHash = source.ContentHash, sources = hashes
                });
                Console.WriteLine($"{source.Tenant}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                if (!response.IsSuccessStatusCode) failed++;
            }

            return failed == 0 ? 0 : 1;
        }

        case "sync-shared":
        {
            var work = Need("--work");
            var sources = await ReadSourcesAsync(work) ?? throw new ArgumentException("No sources.json in the work folder.");
            var capability = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(work, "sources.json")))!["capability"]!.GetValue<string>();
            var now = new Dictionary<string, (string Consent, IReadOnlyCollection<string> Hashes)>();
            foreach (var source in sources)
            {
                var api = Api(source.Tenant);
                var consent = JsonNode.Parse(await api.GetStringAsync("training/status"))!["consent"]!.GetValue<string>();
                IReadOnlyCollection<string> hashes = consent == "none" ? [] // listing datasets is still allowed, but nothing remains to use
                    : [.. JsonNode.Parse(await api.GetStringAsync($"training/datasets?capability={Uri.EscapeDataString(capability)}"))!.AsArray()
                        .OfType<JsonObject>().Select(d => d["contentHash"]!.GetValue<string>())];
                now[source.Tenant] = (consent, hashes);
            }

            var withdrawn = TrainingSteps.Withdrawn(sources, now);
            if (withdrawn.Count == 0) { Console.WriteLine("Every source still contributes."); return 0; }
            foreach (var gone in withdrawn)
            {
                Console.WriteLine($"{gone.Tenant} withdrew (dataset v{gone.Version}).");
                foreach (var other in sources.Where(s => withdrawn.All(w => w.Tenant != s.Tenant)))
                {
                    var response = await Api(other.Tenant).PostAsJsonAsync("training/shared/withdrawals", new { source = gone.ContentHash });
                    Console.WriteLine($"  {other.Tenant}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                }
            }

            Console.WriteLine("Run prepare-shared again without the withdrawn tenants, train, evaluate, and promote before the deadline.");
            return 3;
        }

        default:
            Console.Error.WriteLine($"Unknown command '{command}'.");
            return 64;
    }
}
catch (Exception e) when (e is ArgumentException or InvalidDataException or HttpRequestException or FormatException)
{
    Console.Error.WriteLine(e.Message); // never the token: it is only in the Authorization header
    return 1;
}

HttpClient Api(string? tenant = null)
{
    var variable = tenant is null ? "AI_TRAINING_TOKEN" : TrainingSteps.TokenVariable(tenant);
    var token = Environment.GetEnvironmentVariable(variable);
    if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException($"Set {variable} (a token of the tenant's ai.train account).");
    var client = new HttpClient { BaseAddress = new Uri(Need("--api").TrimEnd('/') + "/api/ai/"), Timeout = TimeSpan.FromMinutes(5) };
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    client.DefaultRequestHeaders.Add("X-Tenant", tenant ?? Need("--tenant"));
    return client;
}

static async Task<IReadOnlyList<SharedSource>?> ReadSourcesAsync(string work)
{
    var path = Path.Combine(work, "sources.json");
    if (!File.Exists(path)) return null;
    var sources = JsonNode.Parse(await File.ReadAllTextAsync(path))!["sources"]!.Deserialize<List<SharedSource>>(JsonSerializerOptions.Web);
    return sources is { Count: > 0 } ? sources : null;
}

static async Task<string> RunAsync(string file, string[] arguments, bool capture = false)
{
    var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, RedirectStandardOutput = capture })!;
    var output = capture ? await process.StandardOutput.ReadToEndAsync() : "";
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new ArgumentException($"{file} {arguments.FirstOrDefault()} failed ({process.ExitCode}).");
    return output;
}
