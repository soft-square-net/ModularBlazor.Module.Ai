using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;

namespace ModularBlazor.Ai.Training;

/// <summary>One contributor of a shared adapter, as the operator's work folder records it (<c>sources.json</c>; never sent to a tenant).</summary>
internal sealed record SharedSource(string Tenant, int DatasetId, int Version, string ContentHash);

/// <summary>The pure steps of the tool (no network, no GPU): checked by the unit tests.</summary>
internal static class TrainingSteps
{
    /// <summary>The <c>seo</c> group of the starter post kind (what the eval uses): the schema the SEO prompt shows the model.</summary>
    public static readonly JsonObject StarterSeoSchema = JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "description": { "type": "string", "title": "Description", "description": "The summary in search results and shares.", "minLength": 1, "maxLength": 300 },
            "keywordLabels": { "type": "array", "title": "Keywords (names)", "items": { "type": "string", "minLength": 1, "maxLength": 64 }, "maxItems": 10 }
          },
          "required": ["description"]
        }
        """)!.AsObject();

    /// <summary>The SHA-256 of the pairs must be the one the manifest and the registry name: anything else is refused.</summary>
    public static bool HashMatches(string data, string expected) =>
        string.Equals(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data))), expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// One training example per pair, in the chat shape QLoRA tools read (<c>{"messages":[system,user,assistant]}</c>): the system and
    /// user messages are built by the module's own <see cref="SeoPrompt"/> (so the adapter learns the prompt it will be served with,
    /// without few-shot examples), and the assistant message is the values the editor kept.
    /// </summary>
    public static string ChatExamples(string data, string capability, JsonObject groupSchema, int maxContextChars)
    {
        if (capability != "seo") throw new InvalidOperationException($"The tool prepares '{capability}' datasets only once that capability is tunable; today it is 'seo'.");
        var output = new StringBuilder();
        foreach (var line in data.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = JsonNode.Parse(line)!.AsObject();
            var culture = pair["culture"]!.GetValue<string>();
            // Format 2: the post's whole title and texts when the export could include them; else (and in format 1) the summary.
            string title;
            IReadOnlyList<string> texts;
            if (pair["title"] is { } wholeTitle && pair["texts"] is JsonArray wholeTexts)
            {
                title = wholeTitle.GetValue<string>();
                texts = [.. wholeTexts.Select(t => t!.GetValue<string>())];
            }
            else
            {
                var (summaryTitle, text) = Split(pair["input"]!.GetValue<string>());
                (title, texts) = (summaryTitle, [text]);
            }

            var empty = JsonSerializer.SerializeToElement(new { });
            var post = new PostForAi(0, 0, title, pair["postKind"]?.GetValue<string>() ?? "post", 0, empty, empty, texts);
            var messages = SeoPrompt.Build(post, new JsonObject(), groupSchema, culture, maxContextChars);
            var answer = pair["output"]!.ToJsonString();
            var example = new JsonObject
            {
                ["messages"] = new JsonArray(messages.Select(Message).Append(new JsonObject { ["role"] = "assistant", ["content"] = answer }).ToArray<JsonNode?>())
            };
            output.Append(example.ToJsonString()).Append('\n');
        }

        return output.ToString();
    }

    /// <summary>A4 keeps the input as "title — text" (<c>FewShotPrompt.Summary</c>).</summary>
    public static (string Title, string Text) Split(string summary)
    {
        var at = summary.IndexOf(" — ", StringComparison.Ordinal);
        return at < 0 ? ("", summary) : (summary[..at], summary[(at + 3)..]);
    }

    private static JsonNode Message(ChatMessage m) => new JsonObject { ["role"] = m.Role.Value, ["content"] = m.Text };

    /// <summary>
    /// Whether a training run may start now: only when asked (<c>--run</c>), only while the module says the off-hours window is open,
    /// and only when the tenant's consent is not none. Null: it may; otherwise why not.
    /// </summary>
    public static string? MayTrain(bool run, bool windowOpen, string consent, bool ignoreWindow)
    {
        if (!run) return "dry run: add --run to train (it uses the GPU)";
        if (consent == "none") return "the tenant's training consent is none";
        if (!windowOpen && !ignoreWindow) return "the off-hours training window is closed (GET /api/ai/training/status)";
        return null;
    }

    /// <summary>
    /// The Ollama Modelfile for the trained model. A merged GGUF (the default) replaces the FROM line of the base model's own
    /// Modelfile (<c>ollama show BASE --modelfile</c>), so the chat template, stop words and parameters carry over. A LoRA adapter
    /// sits on the base model instead (Ollama reads adapters of some architectures only).
    /// </summary>
    public static string Modelfile(string baseOllamaModel, string? baseModelfile, string? ggufFile, string? adapterDir)
    {
        if (ggufFile is not null)
        {
            if (string.IsNullOrWhiteSpace(baseModelfile)) throw new ArgumentException("A merged GGUF needs the base model's Modelfile for its template.");
            var lines = baseModelfile.Replace("\r\n", "\n").Split('\n')
                .Where(l => !l.TrimStart().StartsWith('#'))
                .Select(l => l.StartsWith("FROM ", StringComparison.OrdinalIgnoreCase) ? $"FROM ./{Path.GetFileName(ggufFile)}" : l);
            return string.Join('\n', lines).Trim() + "\n";
        }

        return adapterDir is not null
            ? $"FROM {baseOllamaModel}\nADAPTER ./{Path.GetFileName(adapterDir.TrimEnd('/', '\\'))}\n"
            : throw new ArgumentException("A Modelfile needs a GGUF file or an adapter folder.");
    }

    /// <summary>The serving name the tool proposes: base, capability, tenant and dataset version (lower case, Ollama-safe).</summary>
    public static string ServingName(string baseOllamaModel, string capability, string tenant, int datasetVersion)
    {
        var raw = $"{baseOllamaModel.Replace(':', '-')}-{capability}-{tenant}-v{datasetVersion}".ToLowerInvariant();
        return new string(raw.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' ? c : '-').ToArray());
    }

    // ---- shared adapters ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The token of one source tenant for the shared commands: env <c>AI_TRAINING_TOKEN_&lt;TENANT&gt;</c> (upper case, other
    /// characters as <c>_</c>), e.g. <c>AI_TRAINING_TOKEN_ACME_NEWS</c> for <c>acme-news</c>.
    /// </summary>
    public static string TokenVariable(string tenant) =>
        "AI_TRAINING_TOKEN_" + new string(tenant.ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());

    /// <summary>The newest contribute-level dataset in a tenant's list (<c>GET /training/datasets</c>), or null.</summary>
    public static JsonObject? LatestContribute(JsonArray datasets) =>
        datasets.OfType<JsonObject>()
            .Where(d => d["consentLevel"]?.GetValue<string>() == "contribute")
            .OrderByDescending(d => d["version"]!.GetValue<int>())
            .FirstOrDefault();

    /// <summary>
    /// The sources that withdrew since a shared adapter was trained: the tenant no longer contributes, or its dataset is gone
    /// (lowering consent deletes the datasets above the new level; so does retention). <paramref name="now"/> per tenant: its
    /// consent and the content hashes of its datasets today.
    /// </summary>
    public static IReadOnlyList<SharedSource> Withdrawn(IEnumerable<SharedSource> sources, IReadOnlyDictionary<string, (string Consent, IReadOnlyCollection<string> Hashes)> now) =>
        [.. sources.Where(s => !now.TryGetValue(s.Tenant, out var t) || t.Consent != "contribute"
            || !t.Hashes.Contains(s.ContentHash, StringComparer.OrdinalIgnoreCase))];

    /// <summary>
    /// The serving name of a shared adapter: base, capability, "shared" and the first 8 hex of the hash of its sources (the same
    /// sources give the same name; no tenant in it).
    /// </summary>
    public static string SharedServingName(string baseOllamaModel, string capability, IEnumerable<string> sourceHashes)
    {
        var joined = string.Join(',', sourceHashes.Select(h => h.ToLowerInvariant()).Order(StringComparer.Ordinal));
        var tag = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined)))[..8];
        return ServingName(baseOllamaModel, capability, "shared", 0).Replace("-v0", "-" + tag);
    }

    /// <summary>Reads an eval report written by <c>eval/Ai.Eval --report</c>, as the module's request type.</summary>
    public static EvalReportRequest ReadReport(string json) =>
        JsonSerializer.Deserialize<EvalReportRequest>(json, JsonSerializerOptions.Web) ?? throw new InvalidDataException("The report is empty.");
}
