using System.Reflection;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.FormatAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;

/// <summary>
/// The module's tenant data: schema "ai" in each tenant's database (table prefix on engines without schemas): the
/// tenant's providers (with their encrypted keys), its settings and policies, the usage records, and the formats the
/// assistant created with the editors' dispositions (no post text), and the feedback on suggestions (A4: a short summary of the input, the draft and the final values, the disposition and the consent in force; kept for <c>Ai:FeedbackRetentionDays</c>). Behavior events (A5: a type, a closed-list token, the post kind, the desk and the time; never text) and each user's opt-out are kept for <c>Ai:BehaviorRetentionDays</c> and read back only for their own user. Jobs are not stored.
/// The platform's <see cref="TenantDbContext"/> adds the tenant filter on every <c>ITenantOwned</c> entity, stamps the
/// tenant on save and dispatches domain events. The module neither publishes nor subscribes to integration events (it
/// sends live messages only), so there is no outbox here.
/// </summary>
public sealed class AiDbContext(DbContextOptions<AiDbContext> options, ITenantContext tenant) : TenantDbContext(options, tenant)
{
    protected override string Schema => "ai";

    public DbSet<AiProvider> Providers => Set<AiProvider>();
    public DbSet<AiSettings> Settings => Set<AiSettings>();
    public DbSet<AiUsageRecord> Usage => Set<AiUsageRecord>();
    public DbSet<FormatProposal> FormatProposals => Set<FormatProposal>();
    public DbSet<AiFeedback> Feedback => Set<AiFeedback>();
    public DbSet<AiBehaviorEvent> BehaviorEvents => Set<AiBehaviorEvent>();
    public DbSet<AiBehaviorPreference> BehaviorPreferences => Set<AiBehaviorPreference>();
    public DbSet<TrainingDataset> TrainingDatasets => Set<TrainingDataset>();
    public DbSet<AdapterVersion> Adapters => Set<AdapterVersion>();
    public DbSet<EvalRun> EvalRuns => Set<EvalRun>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());

        if (Database.ProviderName == "Oracle.EntityFrameworkCore")
        {
            // Oracle maps an unbounded string to NVARCHAR2(2000). These hold more: a dataset's pairs and manifest (megabytes),
            // feedback values (up to 8,000 characters) and page-format trees. None of them is compared in a query (Oracle
            // cannot compare an NCLOB; IS NULL works).
            modelBuilder.Entity<TrainingDataset>().Property(x => x.Content).HasColumnType("NCLOB");
            modelBuilder.Entity<TrainingDataset>().Property(x => x.Manifest).HasColumnType("NCLOB");
            modelBuilder.Entity<AiFeedback>().Property(x => x.Draft).HasColumnType("NCLOB");
            modelBuilder.Entity<AiFeedback>().Property(x => x.Final).HasColumnType("NCLOB");
            modelBuilder.Entity<FormatProposal>().Property(x => x.ProposedTrees).HasColumnType("NCLOB");
            modelBuilder.Entity<FormatProposal>().Property(x => x.SavedTrees).HasColumnType("NCLOB");
            modelBuilder.Entity<AdapterVersion>().Property(x => x.Sources).HasColumnType("NCLOB");

            // Oracle stores '' as NULL, and "no region rule" is '': the column takes NULL there and reads back as ''.
            modelBuilder.Entity<AiSettings>().Property(x => x.AllowedRegions).IsRequired(false);
        }
    }
}
