using Ardalis.Specification;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;

namespace soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;

/// <summary>
/// One immutable, versioned export of a tenant's feedback for training (A6). The pairs, the manifest and the content hash are
/// fixed when the dataset is made: nothing here has a setter or a way to change, so a dataset can be deleted (retention,
/// revoked consent, the tenant leaving) but never edited, and an adapter always names exactly the data it was trained on.
/// <para><see cref="ConsentLevel"/> is the consent the records were selected for (<see cref="TrainingConsent.OwnAdapter"/> or
/// <see cref="TrainingConsent.Contribute"/>); only records whose consent snapshot allowed that level are inside.</para>
/// </summary>
public sealed class TrainingDataset : AggregateRoot<int>, ITenantOwned
{
    public const int CapabilityLength = 30;
    public const int UserIdLength = 128;
    public const int HashLength = 64;

    private TrainingDataset() { } // EF Core

    public string TenantId { get; set; } = "";
    public string Capability { get; private set; } = "";

    /// <summary>1, 2, 3... per tenant and capability.</summary>
    public int Version { get; private set; }

    public TrainingConsent ConsentLevel { get; private set; }

    /// <summary>The number of pairs (JSON lines) in <see cref="Content"/>.</summary>
    public int RecordCount { get; private set; }

    /// <summary>The manifest (JSON): filters, counts, exclusions, the format; what a trainer reads before the data.</summary>
    public string Manifest { get; private set; } = "";

    /// <summary>SHA-256 (hex) of <see cref="Content"/>: the trainer checks it, and the adapter records it.</summary>
    public string ContentHash { get; private set; } = "";

    /// <summary>The pairs, one JSON object per line (JSONL).</summary>
    public string Content { get; private set; } = "";

    public string CreatedBy { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }

    public static TrainingDataset Create(string capability, int version, TrainingConsent level, int recordCount, string manifest,
        string contentHash, string content, string createdBy, DateTimeOffset now)
    {
        if (level is not (TrainingConsent.OwnAdapter or TrainingConsent.Contribute)) throw new DomainException("A dataset is made for own-adapter or contribute consent.");
        if (version < 1) throw new DomainException("A dataset version starts at 1.");
        if (recordCount < 1) throw new DomainException("A dataset has at least one pair.");
        if (string.IsNullOrWhiteSpace(createdBy)) throw new DomainException("A dataset needs the user who made it.");
        return new TrainingDataset
        {
            Capability = capability, Version = version, ConsentLevel = level, RecordCount = recordCount, Manifest = manifest,
            ContentHash = contentHash, Content = content, CreatedBy = createdBy.Length <= UserIdLength ? createdBy : createdBy[..UserIdLength], CreatedAt = now
        };
    }
}

/// <summary>A tenant's datasets of one capability, newest version first (all capabilities when null).</summary>
public sealed class DatasetsSpec : Specification<TrainingDataset>
{
    public DatasetsSpec(string? capability = null)
    {
        if (capability is not null) Query.Where(d => d.Capability == capability);
        Query.OrderByDescending(d => d.Version);
    }
}

public sealed class DatasetByIdSpec : Specification<TrainingDataset>
{
    public DatasetByIdSpec(int id) => Query.Where(d => d.Id == id);
}
