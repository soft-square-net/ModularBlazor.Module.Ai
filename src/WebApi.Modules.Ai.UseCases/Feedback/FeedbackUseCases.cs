using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;

/// <summary>What the editor did, as the panel reports it: <c>applied</c> (with the values the editor kept) or <c>rejected</c>.</summary>
public static class FeedbackDecisions
{
    public const string Applied = "applied";
    public const string Rejected = "rejected";
}

/// <summary>The body of <c>POST /feedback</c>. <see cref="Final"/>: the values the editor kept (the group's values of a <c>values</c> suggestion, the text of a <c>text</c> one); omitted when rejected.</summary>
public sealed record FeedbackRequest(string JobId, string PatchId, string Decision, JsonElement? Final = null);

/// <summary>What recording did: <see cref="Recorded"/> false with a <see cref="Reason"/> (<c>off</c>: the tenant does not record feedback).</summary>
public sealed record FeedbackResult(bool Recorded, string? Disposition, string? Reason);

/// <summary>How the content of a suggestion is read for feedback: only the targets whose result the editor decides on in the panel.</summary>
public static class FeedbackShape
{
    public static bool Supports(string target) => target is PatchTargets.Values or PatchTargets.Text;

    /// <summary>What the assistant proposed, as JSON text; null when the target is not one feedback is kept for.</summary>
    public static string? Draft(SuggestionPatch patch) => patch.Target switch
    {
        PatchTargets.Values when patch.Values is { } v => Normalize(v.Set),
        PatchTargets.Text when patch.Text is { } t => JsonSerializer.Serialize(t.Text),
        _ => null
    };

    /// <summary>Canonical JSON text (object keys sorted), so equal values compare equal whatever their order.</summary>
    public static string Normalize(JsonElement value) => Canonical(JsonNode.Parse(value.GetRawText())).ToJsonString();

    private static JsonNode? Canonical(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Canonical(p.Value?.DeepClone())))),
        JsonArray a => new JsonArray(a.Select(n => Canonical(n?.DeepClone())).ToArray()),
        _ => node?.DeepClone()
    };

    public static string Hash(string input) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    /// <summary>The hash of a post's whole input (its title and texts) as the SEO capability saw it; the export compares it again.</summary>
    public static string InputHash(Seo.PostForAi post) => Hash(post.Title + Environment.NewLine + string.Join(Environment.NewLine, post.Texts));
}

/// <summary>
/// POST /feedback: the editor applied or dismissed one suggestion of a finished job. The server takes the draft, the culture, the
/// input summary and what served it from the job's own result, never from the client, so a record cannot claim a
/// suggestion the assistant did not make. Recorded only when the tenant has feedback on (<see cref="AiSettings.LearnFromFeedback"/>),
/// with the tenant's training consent as it is now. One record per suggestion; a second report of the same one is ignored.
/// Expired records of the tenant are purged on the way.
/// </summary>
public sealed record RecordFeedbackCommand(FeedbackRequest Request) : ICommand<Result<FeedbackResult>>;

public sealed class RecordFeedbackHandler(IAiJobStore jobs, IAccessScopes access, ITenantContext tenant, IReadRepository<AiSettings> settings,
    IRepository<AiFeedback> feedback, IOptions<AiOptions> options, TimeProvider clock) : ICommandHandler<RecordFeedbackCommand, Result<FeedbackResult>>
{
    public async ValueTask<Result<FeedbackResult>> Handle(RecordFeedbackCommand command, CancellationToken ct)
    {
        var request = command.Request;
        if (request.Decision is not (FeedbackDecisions.Applied or FeedbackDecisions.Rejected))
            return Result<FeedbackResult>.Invalid(new ValidationError(nameof(request.Decision), "The decision is 'applied' or 'rejected'."));
        if (request.Decision == FeedbackDecisions.Applied && request.Final is not { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) })
            return Result<FeedbackResult>.Invalid(new ValidationError(nameof(request.Final), "Send the values the editor kept."));

        var job = JobAccess.Find(jobs, request.JobId, access, tenant);
        if (job is null) return Result<FeedbackResult>.NotFound(JobAccess.NotFound(request.JobId));
        if (job.Result is not { } result) return Result<FeedbackResult>.Conflict("The job has no result to give feedback on.");
        var patch = result.Patches.FirstOrDefault(p => p.Id == request.PatchId);
        if (patch is null) return Result<FeedbackResult>.NotFound($"The job has no suggestion '{request.PatchId}'.");
        if (FeedbackShape.Draft(patch) is not { } draft)
            return Result<FeedbackResult>.Invalid(new ValidationError(nameof(request.PatchId), "Feedback is kept for values and text suggestions."));

        var tenantSettings = await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) ?? AiSettings.Default();
        if (!tenantSettings.LearnFromFeedback) return new FeedbackResult(false, null, "off");
        if (result.Context is not { } context) return new FeedbackResult(false, null, "no-context");

        var now = clock.GetUtcNow();
        await feedback.DeleteRangeAsync(new ExpiredFeedbackSpec(now), ct);
        if (await feedback.FirstOrDefaultAsync(new FeedbackOfPatchSpec(job.Id, patch.Id), ct) is { } known)
            return new FeedbackResult(false, known.Disposition, "already-recorded");

        string? final = null;
        var disposition = FeedbackDispositions.Rejected;
        if (request.Decision == FeedbackDecisions.Applied)
        {
            final = patch.Target == PatchTargets.Values ? FeedbackShape.Normalize(request.Final!.Value)
                : request.Final!.Value.ValueKind == JsonValueKind.String ? JsonSerializer.Serialize(request.Final.Value.GetString()) : null;
            if (final is null) return Result<FeedbackResult>.Invalid(new ValidationError(nameof(request.Final), "A text suggestion's final value is a string."));
            disposition = final == draft ? FeedbackDispositions.Accepted : FeedbackDispositions.Edited;
        }

        var record = AiFeedback.Capture(job.Id, patch.Id, job.UserId, job.Capability, patch.Target, context.PostKind, context.Culture, context.InputHash,
            context.InputSummary, draft, final, disposition, result.ServedBy, result.External,
            tenantSettings.TrainingConsent, now, options.Value.FeedbackRetentionDays, context.PostId);
        await feedback.AddAsync(record, ct);
        return new FeedbackResult(true, disposition, null);
    }
}

/// <summary>DELETE /feedback: the tenant deletes everything recorded (the examples go with it).</summary>
public sealed record DeleteFeedbackCommand : ICommand<Result<int>>;

public sealed class DeleteFeedbackHandler(IRepository<AiFeedback> feedback) : ICommandHandler<DeleteFeedbackCommand, Result<int>>
{
    public async ValueTask<Result<int>> Handle(DeleteFeedbackCommand command, CancellationToken ct)
    {
        var all = await feedback.ListAsync(new ExpiredFeedbackSpec(null), ct);
        await feedback.DeleteRangeAsync(all, ct);
        return all.Count;
    }
}
