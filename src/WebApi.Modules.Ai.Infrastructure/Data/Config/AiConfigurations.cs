using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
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
        p.Property(x => x.ChatModel).HasMaxLength(AiProvider.ModelMaxLength);
        p.Property(x => x.StructuredModel).HasMaxLength(AiProvider.ModelMaxLength);
        // Bounded, so every engine stores it as an ordinary string column (Oracle: NVARCHAR2(2000) is too small: 4000).
        p.Property(x => x.ProtectedSecret).HasMaxLength(AiProvider.ProtectedSecretMaxLength);
        p.Property(x => x.SecretHint).HasMaxLength(AiProvider.SecretHintLength * 2);
        p.Property(x => x.CreatedBy).HasMaxLength(AiProvider.UserIdLength);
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
        u.Ignore(x => x.TotalTokens);
        u.HasIndex(x => new { x.TenantId, x.At });
    }
}
