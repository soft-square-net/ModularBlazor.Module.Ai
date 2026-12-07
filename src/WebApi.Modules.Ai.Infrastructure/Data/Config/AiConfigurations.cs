using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.FormatAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Config;

public sealed class AiProviderConfiguration : IEntityTypeConfiguration<AiProvider>
{
    public void Configure(EntityTypeBuilder<AiProvider> p)
    {
        p.ToTable("providers");
        p.Property(x => x.Name).HasMaxLength(AiProvider.NameMaxLength);
        p.Property(x => x.Kind).HasMaxLength(AiProvider.KindMaxLength);
        p.Property(x => x.Endpoint).HasMaxLength(AiProvider.EndpointMaxLength);
        p.Property(x => x.Region).HasMaxLength(AiProvider.RegionMaxLength);
        p.Property(x => x.ApiVersion).HasMaxLength(AiProvider.ApiVersionMaxLength);
        p.Property(x => x.ChatModel).HasMaxLength(AiProvider.ModelMaxLength);
        p.Property(x => x.StructuredModel).HasMaxLength(AiProvider.ModelMaxLength);
        // Bounded, so every engine stores it as an ordinary string column (Oracle: NVARCHAR2(2000) is too small: 4000).
        p.Property(x => x.ProtectedSecret).HasMaxLength(AiProvider.ProtectedSecretMaxLength);
        p.Property(x => x.SecretHint).HasMaxLength(AiProvider.SecretHintLength * 2);
        p.Property(x => x.CreatedBy).HasMaxLength(AiProvider.UserIdLength);
        p.Property(x => x.InputPricePerMillion).HasPrecision(18, 6);
        p.Property(x => x.OutputPricePerMillion).HasPrecision(18, 6);
        p.Property(x => x.Currency).HasMaxLength(3);
        p.Property(x => x.Version).IsConcurrencyToken();
        p.Ignore(x => x.IsLocal);
        p.Ignore(x => x.HasSecret);
        p.HasIndex(x => new { x.TenantId, x.Name });
    }
}

public sealed class AiSettingsConfiguration : IEntityTypeConfiguration<AiSettings>
{
    public void Configure(EntityTypeBuilder<AiSettings> s)
    {
        s.ToTable("settings");
        s.Property(x => x.UpdatedBy).HasMaxLength(AiSettings.UserIdLength);
        s.Property(x => x.Version).IsConcurrencyToken();
        s.Property(x => x.TrainingConsent).HasConversion<int>();
        s.Property(x => x.AllowedRegions).HasMaxLength(AiSettings.AllowedRegionsMaxLength)
            .HasField("_allowedRegions").UsePropertyAccessMode(PropertyAccessMode.Field);
        s.Ignore(x => x.RegionList);
        s.HasIndex(x => x.TenantId).IsUnique();
        s.HasMany(x => x.Policies).WithOne().HasForeignKey(x => x.AiSettingsId).OnDelete(DeleteBehavior.Cascade);
        s.Navigation(x => x.Policies).HasField("_policies").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class CapabilityPolicyConfiguration : IEntityTypeConfiguration<CapabilityPolicy>
{
    public void Configure(EntityTypeBuilder<CapabilityPolicy> p)
    {
        p.ToTable("capability_policies");
        p.Property(x => x.Capability).HasMaxLength(CapabilityPolicy.CapabilityMaxLength);
        p.Property(x => x.Mode).HasConversion<int>();
        p.HasIndex(x => new { x.AiSettingsId, x.Capability }).IsUnique();
    }
}

public sealed class AiUsageRecordConfiguration : IEntityTypeConfiguration<AiUsageRecord>
{
    public void Configure(EntityTypeBuilder<AiUsageRecord> u)
    {
        u.ToTable("usage");
        u.Property(x => x.UserId).HasMaxLength(AiUsageRecord.UserIdLength);
        u.Property(x => x.Capability).HasMaxLength(CapabilityPolicy.CapabilityMaxLength);
        u.Property(x => x.ProviderKind).HasMaxLength(AiProvider.KindMaxLength);
        u.Property(x => x.Model).HasMaxLength(AiProvider.ModelMaxLength);
        u.Property(x => x.Outcome).HasMaxLength(AiUsageRecord.OutcomeMaxLength);
        u.Property(x => x.Cost).HasPrecision(18, 8);
        u.Property(x => x.Currency).HasMaxLength(3);
        u.Property(x => x.Trigger).HasMaxLength(UsageTriggers.MaxLength);
        u.Ignore(x => x.TotalTokens);
        u.HasIndex(x => new { x.TenantId, x.At });
    }
}

public sealed class FormatProposalConfiguration : IEntityTypeConfiguration<FormatProposal>
{
    public void Configure(EntityTypeBuilder<FormatProposal> f)
    {
        f.ToTable("format_proposals");
        f.Property(x => x.PatchId).HasMaxLength(FormatProposal.PatchIdLength);
        f.Property(x => x.JobId).HasMaxLength(FormatProposal.PatchIdLength);
        f.Property(x => x.UserId).HasMaxLength(FormatProposal.UserIdLength);
        f.Property(x => x.PostKind).HasMaxLength(FormatProposal.KindLength);
        f.Property(x => x.DisplayKey).HasMaxLength(FormatProposal.KeyLength);
        f.Property(x => x.Title).HasMaxLength(FormatProposal.TitleLength);
        f.Property(x => x.Culture).HasMaxLength(FormatProposal.CultureLength);
        f.Property(x => x.Device).HasMaxLength(FormatProposal.DeviceLength);
        f.Property(x => x.Features).HasMaxLength(FormatProposal.FeaturesLength);
        f.Property(x => x.Examples).HasMaxLength(FormatProposal.ExamplesLength);
        f.Property(x => x.ServedBy).HasMaxLength(FormatProposal.ServedByLength);
        f.Property(x => x.Disposition).HasMaxLength(FormatProposal.DispositionLength);
        // The trees are unbounded text (up to MaxTreeLength): nvarchar(max), text, longtext or NCLOB.
        f.Property(x => x.ProposedTrees);
        f.Property(x => x.SavedTrees);
        f.HasIndex(x => new { x.TenantId, x.PatchId }).IsUnique();
        f.HasIndex(x => new { x.TenantId, x.PostKind, x.CreatedAt });
    }
}

public sealed class AiFeedbackConfiguration : IEntityTypeConfiguration<AiFeedback>
{
    public void Configure(EntityTypeBuilder<AiFeedback> f)
    {
        f.ToTable("feedback");
        f.Property(x => x.JobId).HasMaxLength(AiFeedback.IdLength);
        f.Property(x => x.PatchId).HasMaxLength(AiFeedback.IdLength);
        f.Property(x => x.UserId).HasMaxLength(AiFeedback.UserIdLength);
        f.Property(x => x.Capability).HasMaxLength(CapabilityPolicy.CapabilityMaxLength);
        f.Property(x => x.Target).HasMaxLength(CapabilityPolicy.CapabilityMaxLength);
        f.Property(x => x.PostKind).HasMaxLength(AiFeedback.KindLength);
        f.Property(x => x.Culture).HasMaxLength(AiFeedback.CultureLength);
        f.Property(x => x.InputHash).HasMaxLength(AiFeedback.HashLength);
        f.Property(x => x.InputSummary).HasMaxLength(AiFeedback.InputMaxLength);
        f.Property(x => x.Disposition).HasMaxLength(16);
        f.Property(x => x.ServedBy).HasMaxLength(AiFeedback.ServedByLength);
        f.Property(x => x.ConsentAtCapture).HasConversion<int>();
        // The values are bounded text (up to ValuesMaxLength): nvarchar(max), text, longtext or NCLOB.
        f.Property(x => x.Draft);
        f.Property(x => x.Final);
        f.HasIndex(x => new { x.TenantId, x.JobId, x.PatchId }).IsUnique();
        f.HasIndex(x => new { x.TenantId, x.Capability, x.Target, x.Culture, x.CapturedAt });
        f.HasIndex(x => x.ExpiresAt);
    }
}

public sealed class AiBehaviorEventConfiguration : IEntityTypeConfiguration<AiBehaviorEvent>
{
    public void Configure(EntityTypeBuilder<AiBehaviorEvent> e)
    {
        e.ToTable("behavior_events");
        e.Property(x => x.UserId).HasMaxLength(AiBehaviorEvent.UserIdLength);
        e.Property(x => x.Type).HasMaxLength(24);
        e.Property(x => x.Subject).HasMaxLength(BehaviorEvents.SubjectLength);
        e.Property(x => x.PostKind).HasMaxLength(AiBehaviorEvent.KindLength);
        e.HasIndex(x => new { x.TenantId, x.UserId, x.OccurredAt });
        e.HasIndex(x => x.ExpiresAt);
    }
}

public sealed class AiBehaviorPreferenceConfiguration : IEntityTypeConfiguration<AiBehaviorPreference>
{
    public void Configure(EntityTypeBuilder<AiBehaviorPreference> p)
    {
        p.ToTable("behavior_preferences");
        p.Property(x => x.UserId).HasMaxLength(AiBehaviorEvent.UserIdLength);
        p.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
    }
}

public sealed class TrainingDatasetConfiguration : IEntityTypeConfiguration<TrainingDataset>
{
    public void Configure(EntityTypeBuilder<TrainingDataset> d)
    {
        d.ToTable("training_datasets");
        d.Property(x => x.Capability).HasMaxLength(TrainingDataset.CapabilityLength);
        d.Property(x => x.ConsentLevel).HasConversion<int>();
        d.Property(x => x.ContentHash).HasMaxLength(TrainingDataset.HashLength);
        d.Property(x => x.CreatedBy).HasMaxLength(TrainingDataset.UserIdLength);
        // The manifest and the pairs are text of bounded size (nvarchar(max), text, longtext or NCLOB).
        d.Property(x => x.Manifest);
        d.Property(x => x.Content);
        d.HasIndex(x => new { x.TenantId, x.Capability, x.Version }).IsUnique();
    }
}

public sealed class AdapterVersionConfiguration : IEntityTypeConfiguration<AdapterVersion>
{
    public void Configure(EntityTypeBuilder<AdapterVersion> a)
    {
        a.ToTable("adapters");
        a.Property(x => x.Capability).HasMaxLength(CapabilityPolicy.CapabilityMaxLength);
        a.Property(x => x.BaseModel).HasMaxLength(AdapterVersion.ModelLength);
        a.Property(x => x.ServingModel).HasMaxLength(AdapterVersion.ModelLength);
        a.Property(x => x.PreviousModel).HasMaxLength(AdapterVersion.ModelLength);
        a.Property(x => x.Status).HasConversion<int>();
        a.Property(x => x.Kind).HasConversion<int>();
        a.Property(x => x.Sources);
        a.Ignore(x => x.SourceHashes);
        a.Property(x => x.RegisteredBy).HasMaxLength(TrainingDataset.UserIdLength);
        a.HasIndex(x => new { x.TenantId, x.Capability, x.Status });
        a.HasIndex(x => new { x.TenantId, x.ServingModel }).IsUnique();
    }
}

public sealed class EvalRunConfiguration : IEntityTypeConfiguration<EvalRun>
{
    public void Configure(EntityTypeBuilder<EvalRun> e)
    {
        e.ToTable("eval_runs");
        e.Property(x => x.Role).HasMaxLength(16);
        e.Property(x => x.Model).HasMaxLength(EvalRun.NameLength);
        e.Property(x => x.EvalSet).HasMaxLength(EvalRun.NameLength);
        e.Property(x => x.EvalSetHash).HasMaxLength(TrainingDataset.HashLength);
        e.Property(x => x.ReportedBy).HasMaxLength(TrainingDataset.UserIdLength);
        e.Property(x => x.Scores);
        e.HasIndex(x => new { x.TenantId, x.AdapterId, x.Role });
    }
}
