namespace soft.square.net.WebApi.Modules.Ai.UseCases;

/// <summary>Module settings (section <c>Ai</c>; defaults in the manifest, changed on the Host Modules page).</summary>
public sealed class AiOptions
{
    /// <summary>The largest page a list returns.</summary>
    public int MaxPageSize { get; set; } = 100;

    /// <summary>The gateway's address, for the calls to Content and DynamicFields (made as the caller).</summary>
    public string ApiBaseUrl { get; set; } = "";

    /// <summary>The operator's local Ollama: the default local provider of every tenant that has none of its own.</summary>
    public OllamaOptions Ollama { get; set; } = new();

    /// <summary>Evaluation and opt-in fine-tuning (A6).</summary>
    public TrainingOptions Training { get; set; } = new();

    /// <summary>How long a finished job's text and result stay readable (catch-up and result), in minutes.</summary>
    public int JobRetentionMinutes { get; set; } = 10;

    /// <summary>How often streamed text is sent to the browser, in milliseconds (chunks are batched, not sent per token).</summary>
    public int ChunkIntervalMs { get; set; } = 120;

    /// <summary>The most jobs waiting for a model at once; more are refused (429) instead of queueing forever.</summary>
    public int MaxQueuedJobs { get; set; } = 50;

    /// <summary>The most characters of a post's text put into a prompt (the rest is cut, so prompts fit the model's context).</summary>
    public int MaxContextChars { get; set; } = 6000;

    /// <summary>The longest a model call may take, in seconds.</summary>
    public int CallTimeoutSeconds { get; set; } = 180;

    /// <summary>The most passages of other posts that ground a compose or rephrase (A2); 0 turns grounding off.</summary>
    public int GroundingPassages { get; set; } = 3;

    /// <summary>The most characters of each grounding passage; all of them together stay within the model's context budget.</summary>
    public int GroundingPassageChars { get; set; } = 400;

    /// <summary>How long recorded feedback is kept, in days (A4); older records are purged. 0: until the tenant deletes them.</summary>
    public int FeedbackRetentionDays { get; set; } = 365;

    /// <summary>
    /// How long recorded behavior events are kept, in days (A5): older ones are no longer read and are purged (on the way, and by
    /// the module's purge job). Counted from each event's time, so a shorter value applies to events already stored. 0: until the
    /// user or the tenant deletes them.
    /// </summary>
    public int BehaviorRetentionDays { get; set; } = 90;

    /// <summary>How often the purge job removes expired behavior events of every tenant, in minutes (default 6 hours).</summary>
    public int BehaviorPurgeIntervalMinutes { get; set; } = 360;

    /// <summary>The most behavior events one request may carry.</summary>
    public int BehaviorBatchSize { get; set; } = 20;

    /// <summary>How many shortcut chips the panel shows (A5).</summary>
    public int ShortcutCount { get; set; } = 4;

    /// <summary>How far back a user's own events count when ranking their chips, in days (A5).</summary>
    public int ShortcutRecentDays { get; set; } = 30;

    /// <summary>The most of a tenant's accepted pairs put into a prompt as examples (A4); 0 turns few-shot examples off.</summary>
    public int FewShotExamples { get; set; } = 2;

    /// <summary>The most characters of each example's input and of its output.</summary>
    public int FewShotChars { get; set; } = 600;

    /// <summary>How many of the newest kept pairs are considered when picking the examples nearest to the input.</summary>
    public int FewShotCandidates { get; set; } = 40;

    /// <summary>How many of the nearest published posts vote on a post's keywords (A3); 0 turns the votes off.</summary>
    public int KeywordVotePosts { get; set; } = 5;
}

/// <summary>The operator's Ollama server (section <c>Ai:Ollama</c>).</summary>
public sealed class OllamaOptions
{
    /// <summary>The server's address, e.g. <c>http://localhost:11434</c>. Empty: tenants need a local provider of their own.</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>The model for streaming (compose, rephrase).</summary>
    public string ChatModel { get; set; } = "qwen3:8b";

    /// <summary>The model for structured answers (SEO, analysis); empty: <see cref="ChatModel"/>.</summary>
    public string StructuredModel { get; set; } = "";

    /// <summary>The most calls the GPU serves at once (Ollama's OLLAMA_NUM_PARALLEL); the rest wait, by priority.</summary>
    public int Parallel { get; set; } = 2;

    public string ModelFor(bool structured) => structured && !string.IsNullOrWhiteSpace(StructuredModel) ? StructuredModel : ChatModel;
}

/// <summary>Settings of the evaluation and fine-tuning side (section <c>Ai:Training</c>); the operator's, not the tenant's.</summary>
public sealed class TrainingOptions
{
    /// <summary>The capabilities that can be exported and tuned. SEO first: it is the one with feedback records and an eval set.</summary>
    public string[] Capabilities { get; set; } = ["seo"];

    /// <summary>The fewest pairs a dataset needs (one adapter per tenant is only worth it with enough accepted pairs).</summary>
    public int MinPairs { get; set; } = 2000;

    /// <summary>The most pairs one dataset holds (the newest are kept).</summary>
    public int MaxPairs { get; set; } = 20000;

    /// <summary>
    /// The most text one dataset holds, in characters (0: no limit). Pairs carry their post's whole text (up to <c>MaxContextChars</c>)
    /// until the dataset reaches it; the rest keep their 600-character summary.
    /// </summary>
    public long MaxDatasetChars { get; set; } = 32_000_000;

    /// <summary>How many dataset versions per capability are kept when a new one is made; older ones an adapter does not use are deleted. 0: all.</summary>
    public int KeepDatasetVersions { get; set; } = 3;

    /// <summary>
    /// The off-hours window (UTC, <c>HH:mm-HH:mm</c>, may pass midnight) in which a trainer may use the serving GPU. Empty: never.
    /// The trainer asks <c>GET /training/status</c>; Module.Ai does not start or stop training.
    /// </summary>
    public string Window { get; set; } = "01:00-05:00";

    /// <summary>The share of users a promoted adapter serves first (10, 50 or 100).</summary>
    public int InitialRolloutPercent { get; set; } = 10;

    /// <summary>
    /// When a contributor withdraws, the shared adapters trained on its data keep serving the other contributors this many days
    /// at most: time for a version without that data to pass the gate. 0: they stop at once.
    /// </summary>
    public int SharedWithdrawalDays { get; set; } = 14;

    public GateOptions Gate { get; set; } = new();
}

/// <summary>The promotion gate: an adapter must not be worse than the model it replaces, in every culture, on the same fixed set.</summary>
public sealed class GateOptions
{
    /// <summary>The fewest eval posts per culture a report must cover.</summary>
    public int MinEvalPerCulture { get; set; } = 30;

    /// <summary>How much better the keyword F1 must be than the baseline's.</summary>
    public double MinKeywordF1Gain { get; set; } = 0.03;

    /// <summary>The slowest p95 latency allowed, as a multiple of the baseline's.</summary>
    public double MaxP95Ratio { get; set; } = 1.5;
}
