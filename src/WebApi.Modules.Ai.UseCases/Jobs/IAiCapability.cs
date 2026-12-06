using System.Text.Json;
using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.UseCases.Patches;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;

/// <summary>Where a capability writes the text it streams (batched and sent to the user's live topic by the runner).</summary>
public interface IJobOutput
{
    void Append(string text);
}

/// <summary>Token counts of the model calls a capability made, for metering.</summary>
public sealed class UsageTally
{
    public long InputTokens { get; private set; }
    public long OutputTokens { get; private set; }

    public void Add(UsageDetails? usage)
    {
        if (usage is null) return;
        InputTokens += usage.InputTokenCount ?? 0;
        OutputTokens += usage.OutputTokenCount ?? 0;
    }
}

/// <summary>Everything a capability gets for one run, in a tenant scope of the module's container.</summary>
public sealed record CapabilityRun(AiJob Job, JsonElement Request, CallerCredentials Caller, IChatClient Chat, IJobOutput Output, UsageTally Usage);

/// <summary>What a capability produced: suggestions and issues, and whether the answer failed validation (for metering).</summary>
public sealed record CapabilityOutcome(IReadOnlyList<SuggestionPatch> Patches, IReadOnlyList<AiIssue> Issues, bool Invalid = false,
    FeedbackContext? Context = null);

/// <summary>
/// One thing the assistant can do (<see cref="Core.Capabilities"/>), run by the job runner once the GPU gate lets it in.
/// Registered in the module's container; the runner picks it by <see cref="Key"/>.
/// </summary>
public interface IAiCapability
{
    string Key { get; }

    ModelPriority Priority { get; }

    Task<CapabilityOutcome> RunAsync(CapabilityRun run, CancellationToken ct);
}

/// <summary>A failure a capability reports to the user as the job's error (a missing post, no seo values, an unreachable module).</summary>
public sealed class CapabilityException(string message, Exception? inner = null) : Exception(message, inner);
