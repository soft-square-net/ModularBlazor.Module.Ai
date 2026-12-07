using System.Security.Cryptography;
using System.Text;
using Ardalis.Specification;

namespace soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;

/// <summary>Where an adapter stands: <c>candidate</c> (registered, may be evaluated), <c>active</c> (serving, fully or partly), <c>retired</c> (replaced or rolled back).</summary>
public enum AdapterStatus
{
    Candidate = 0,
    Active = 1,
    Retired = 2
}

/// <summary>
/// A tenant's own LoRA adapter for one capability (A6), as the trainer reports it: the model name Ollama serves it under
/// (<see cref="ServingModel"/>), the base model it sits on, and the dataset version it was trained on. It becomes
/// <see cref="AdapterStatus.Active"/> only by <see cref="Promote"/>, which the gate decides (see the use case), serves
/// <see cref="RolloutPercent"/> % of the tenant's users (sticky per user), and the rest keep the model it replaced.
/// <para>Rollback is <see cref="Retire"/> plus restoring the adapter it replaced: the serving model name goes back to the previous one in one action.</para>
/// </summary>
public sealed class AdapterVersion : AggregateRoot<int>, ITenantOwned
{
    public const int ModelLength = 160;
    public static readonly int[] RolloutSteps = [10, 50, 100];

    private AdapterVersion() { } // EF Core

    public string TenantId { get; set; } = "";
    public string Capability { get; private set; } = "";

    /// <summary>The model the adapter was trained on, e.g. <c>qwen3:4b</c>.</summary>
    public string BaseModel { get; private set; } = "";

    /// <summary>The model name that serves it (a Modelfile with ADAPTER, or a merged GGUF), e.g. <c>qwen3-4b-seo-acme-v3</c>.</summary>
    public string ServingModel { get; private set; } = "";

    public int DatasetId { get; private set; }
    public int DatasetVersion { get; private set; }

    public AdapterStatus Status { get; private set; }

    /// <summary>0 while a candidate or retired; 10, 50 or 100 while active.</summary>
    public int RolloutPercent { get; private set; }

    /// <summary>The adapter that served before this one was promoted (restored by rollback); null: the base model.</summary>
    public int? PreviousAdapterId { get; private set; }

    /// <summary>The model name that serves the users outside the rollout: the previous adapter's, or the base model's.</summary>
    public string? PreviousModel { get; private set; }

    public string RegisteredBy { get; private set; } = "";
    public DateTimeOffset RegisteredAt { get; private set; }
    public DateTimeOffset? PromotedAt { get; private set; }
    public DateTimeOffset? RetiredAt { get; private set; }

    public static AdapterVersion Register(string capability, string baseModel, string servingModel, TrainingDataset dataset, string by, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(baseModel) || baseModel.Length > ModelLength) throw new DomainException("The base model is required.");
        if (string.IsNullOrWhiteSpace(servingModel) || servingModel.Length > ModelLength) throw new DomainException("The serving model name is required.");
        if (servingModel == baseModel) throw new DomainException("An adapter is served under its own model name, not the base model's.");
        if (dataset.Capability != capability) throw new DomainException("The dataset is for another capability.");
        return new AdapterVersion
        {
            Capability = capability, BaseModel = baseModel.Trim(), ServingModel = servingModel.Trim(), DatasetId = dataset.Id,
            DatasetVersion = dataset.Version, Status = AdapterStatus.Candidate, RegisteredBy = by, RegisteredAt = now
        };
    }

    /// <summary>
    /// Starts serving: <paramref name="current"/> (the adapter now active for the capability, if any) is replaced and
    /// remembered, the users outside the rollout keep <paramref name="previousModel"/>. The caller has checked the gate.
    /// </summary>
    public void Promote(AdapterVersion? current, string previousModel, int percent, DateTimeOffset now)
    {
        if (Status != AdapterStatus.Candidate) throw new DomainException("Only a candidate is promoted.");
        CheckStep(percent);
        current?.Retire(now);
        PreviousAdapterId = current?.Id;
        PreviousModel = previousModel;
        Status = AdapterStatus.Active;
        RolloutPercent = percent;
        PromotedAt = now;
    }

    /// <summary>Widens the rollout (10, 50, 100); it never narrows here (rollback does that).</summary>
    public void SetRollout(int percent)
    {
        if (Status != AdapterStatus.Active) throw new DomainException("Only the active adapter has a rollout.");
        CheckStep(percent);
        if (percent <= RolloutPercent) throw new DomainException($"The rollout is {RolloutPercent} % already; widen it, or roll back.");
        RolloutPercent = percent;
    }

    public void Retire(DateTimeOffset now)
    {
        Status = AdapterStatus.Retired;
        RolloutPercent = 0;
        RetiredAt = now;
    }

    /// <summary>Brings a retired adapter back at 100 % (the one a rollback returns to).</summary>
    public void Restore()
    {
        Status = AdapterStatus.Active;
        RolloutPercent = 100;
        RetiredAt = null;
    }

    private static void CheckStep(int percent)
    {
        if (!RolloutSteps.Contains(percent)) throw new DomainException($"The rollout is {string.Join(", ", RolloutSteps)} %.");
    }

    /// <summary>
    /// The model name for one user: the adapter when the user falls inside the rollout, else the model it replaced (null: the
    /// route's own model). Sticky: the same user, tenant and adapter always give the same answer.
    /// </summary>
    public string? ModelFor(string tenantId, string userId) =>
        Status != AdapterStatus.Active ? null
        : InRollout(tenantId, userId) ? ServingModel : PreviousModel;

    public bool InRollout(string tenantId, string userId)
    {
        if (RolloutPercent >= 100) return true;
        if (RolloutPercent <= 0) return false;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId}|{userId}|{Capability}|{Id}"));
        return BitConverter.ToUInt32(hash, 0) % 100 < RolloutPercent;
    }
}

public sealed class AdapterByIdSpec : Specification<AdapterVersion>
{
    public AdapterByIdSpec(int id) => Query.Where(a => a.Id == id);
}

public sealed class AdaptersSpec : Specification<AdapterVersion>
{
    public AdaptersSpec(string? capability = null)
    {
        if (capability is not null) Query.Where(a => a.Capability == capability);
        Query.OrderByDescending(a => a.Id);
    }
}

/// <summary>The adapter serving (fully or partly) a capability, if any.</summary>
public sealed class ActiveAdapterSpec : Specification<AdapterVersion>
{
    public ActiveAdapterSpec(string capability) => Query.Where(a => a.Capability == capability && a.Status == AdapterStatus.Active);
}
