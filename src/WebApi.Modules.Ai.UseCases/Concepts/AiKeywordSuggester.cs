using System.Collections.Concurrent;
using System.Globalization;
using soft.square.net.WebApi.Contracts.Keywords;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;

/// <summary>Who the current request is (its <c>Authorization</c> header and tenant), for work started in process; null outside a request.</summary>
public interface ICurrentCaller
{
    CallerCredentials? Get();
}

/// <summary>
/// "Suggest with AI": Module.Ai's <see cref="IKeywordSuggester"/> (provider key <c>ai</c>, declared in the manifest),
/// which Module.Seo's keyword suggestions ask with its own sources. On request only: the host never runs it on save.
/// <list type="number">
/// <item>The caller needs <c>ai.use</c> (else the host reports that it refused the caller). The route to the post is
/// Module.Seo's to check (the right to edit it); the post is then read as the caller, so they never get suggestions
/// for text they may not read.</item>
/// <item>A tenant whose <c>keywords</c> policy is Off gets nothing, and no model is called.</item>
/// <item>Otherwise it starts a <see cref="KeywordsCapability"/> job, like any other assistant job: the router picks the
/// model (local-only lock, budget), the job waits at the GPU gate, and its usage is recorded. It waits for the job and
/// turns its concepts into <see cref="KeywordSuggestion"/>s: a concept of the tenant, or a new name (no concept id)
/// with the model's guess of its type, which the editor creates with Keywords' create-concept dialog.</item>
/// </list>
/// The host gives a provider a limited time (<c>Providers:Timeout</c>). When that runs out first, the job is not
/// cancelled: the next ask for the same post, version and language by the same user gets its answer instead of
/// starting another one.
/// </summary>
public sealed class AiKeywordSuggester(JobStarter starter, AiKeywordRuns runs, IAccessScopes access, ITenantContext tenant,
    ICurrentCaller caller) : IKeywordSuggester
{
    public const string ProviderKey = "ai";

    /// <summary>The highest score an AI suggestion gets: the model alone never outranks a strong match in the text.</summary>
    public const double MaxScore = 0.8;

    public string Key => ProviderKey;

    public bool OnRequestOnly => true;

    public async Task<IReadOnlyList<KeywordSuggestion>> SuggestAsync(KeywordSuggestionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.OnRequest) return [];
        if (access.UserId is not { Length: > 0 } userId || !await access.HasPermissionAsync(AiPermissions.Use, ct))
            throw new UnauthorizedAccessException("Suggesting with AI needs ai.use.");
        if (tenant.TenantId is not { Length: > 0 } tenantId) return [];
        if (!int.TryParse(request.PostId, NumberStyles.None, CultureInfo.InvariantCulture, out var postId) || postId <= 0) return [];
        if (caller.Get() is not { } credentials) throw new UnauthorizedAccessException("There is no caller to read the post as.");

        var culture = request.Culture.Trim().ToLowerInvariant();
        var key = AiKeywordRuns.Key(tenantId, userId, request.PostId, request.Version, culture);
        if (runs.Pending(key) is not { } job)
        {
            var body = new ConceptsRequest(postId, culture, request.Chosen, request.Dismissed,
                Math.Clamp(request.Take, 1, KeywordsCapability.MaxConcepts));
            var started = await starter.StartJobAsync(Capabilities.Keywords, body, credentials with { TenantId = tenantId }, ct);
            if (!started.IsSuccess)
                return started.Status switch
                {
                    // The tenant turned the capability off: nothing to suggest, and nothing was called.
                    ResultStatus.Forbidden => [],
                    ResultStatus.Unauthorized => throw new UnauthorizedAccessException("Suggesting with AI needs a signed-in user."),
                    _ => throw new InvalidOperationException(string.Join(" ", started.Errors))
                };
            job = runs.Add(key, started.Value);
        }

        // The host's time limit cancels the wait, never the job: it is kept for the next ask.
        await job.Finished.WaitAsync(ct);
        runs.Delivered(key, job);
        return job.Status switch
        {
            JobStatuses.Done => ToSuggestions(job.Result, request.Take),
            JobStatuses.Failed => throw new InvalidOperationException(job.Error ?? "The assistant failed."),
            _ => throw new OperationCanceledException("The assistant's job was cancelled.")
        };
    }

    /// <summary>
    /// The job's concepts as keyword suggestions, best first: the score scaled to at most <see cref="MaxScore"/>, the
    /// value it fits, and the reasons in the reader's language (the current UI culture): "Suggested by AI", then the
    /// model's own words.
    /// </summary>
    public static IReadOnlyList<KeywordSuggestion> ToSuggestions(AiJobResult? result, int take)
    {
        var concepts = result?.Patches.FirstOrDefault(p => p.Target == PatchTargets.Concepts)?.Concepts;
        if (concepts is null) return [];
        var arabic = Arabic(CultureInfo.CurrentUICulture);
        var label = arabic ? "اقترحه الذكاء الاصطناعي" : "Suggested by AI";
        var related = concepts.RelatedPosts;
        return
        [
            .. concepts.Suggestions
                .Where(s => !string.IsNullOrWhiteSpace(s.Name) || !string.IsNullOrWhiteSpace(s.ConceptId))
                .Take(Math.Max(1, take))
                .Select(s => new KeywordSuggestion(Math.Round(Math.Clamp(s.Score, 0, 1) * MaxScore, 3))
                {
                    ConceptId = s.ConceptId,
                    Name = s.Name,
                    Type = s.Type,
                    Fits = KeywordFits.All.Contains(s.Fit) ? [s.Fit] : [KeywordFits.Keywords],
                    Reasons = ReasonsFor(label, s, related, arabic)
                })
        ];
    }

    /// <summary>"Suggested by AI", the model's words, and (A3) how many of the similar published posts carry the concept.</summary>
    private static IReadOnlyList<string> ReasonsFor(string label, ConceptSuggestion s, int related, bool arabic)
    {
        var reasons = new List<string> { label };
        if (s.Reason is { Length: > 0 } reason) reasons.Add(reason);
        if (s.Votes > 0 && related > 0)
            reasons.Add(arabic ? $"موجود في {s.Votes} من أقرب {related} منشورات مشابهة" : $"On {s.Votes} of the {related} most similar published posts");
        return reasons;
    }

    private static bool Arabic(CultureInfo culture) => culture.TwoLetterISOLanguageName == "ar";
}

/// <summary>
/// The keyword jobs whose answer has not reached the editor yet (a singleton: one per replica, like the job store), so a
/// second ask while one runs, or after the host stopped waiting, gets that job instead of a new model call. A job leaves
/// once its answer is delivered, when it failed or was cancelled, or when the job store has forgotten it.
/// </summary>
public sealed class AiKeywordRuns(IAiJobStore jobs)
{
    private readonly ConcurrentDictionary<string, AiJob> _pending = new(StringComparer.Ordinal);

    public static string Key(string tenantId, string userId, string postId, int version, string culture) =>
        string.Join('\n', tenantId, userId, postId, version.ToString(CultureInfo.InvariantCulture), culture);

    /// <summary>The job to wait for, or null to start one.</summary>
    public AiJob? Pending(string key)
    {
        foreach (var (k, job) in _pending)
            if (Stale(job)) _pending.TryRemove(new KeyValuePair<string, AiJob>(k, job));
        return _pending.TryGetValue(key, out var pending) ? pending : null;
    }

    /// <summary>Keeps <paramref name="job"/> for <paramref name="key"/>; when another ask added one first, that one wins.</summary>
    public AiJob Add(string key, AiJob job) => _pending.GetOrAdd(key, job);

    public void Delivered(string key, AiJob job) => _pending.TryRemove(new KeyValuePair<string, AiJob>(key, job));

    public int Count => _pending.Count;

    private bool Stale(AiJob job) =>
        job.Status is JobStatuses.Failed or JobStatuses.Cancelled || jobs.Find(job.Id) is null;
}
