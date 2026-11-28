using System.Reflection;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Core.NoteAggregate;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;

/// <summary>
/// The module's tenant data: schema "ai" in each tenant's database (table prefix on engines without schemas).
/// The platform's <see cref="TenantDbContext"/> adds the tenant filter on every <c>ITenantOwned</c> entity, stamps the
/// tenant on save and dispatches domain events. The entity mappings are the <c>IEntityTypeConfiguration</c> classes in
/// <c>Data/Config</c>; the migrations, one set per engine, are in <c>Data/Migrations/&lt;Provider&gt;</c>.
/// <para><see cref="UsesIntegrationEvents"/> maps the platform's integration outbox and inbox (tables
/// <c>integration_outbox</c> and <c>integration_inbox</c> in this schema; migration <c>IntegrationEvents</c>). A module
/// that neither publishes nor subscribes removes the override, that migration and <c>AddIntegrationEvents</c>.</para>
/// </summary>
public sealed class AiDbContext(DbContextOptions<AiDbContext> options, ITenantContext tenant) : TenantDbContext(options, tenant)
{
    protected override string Schema => "ai";

    protected override bool UsesIntegrationEvents => true;

    public DbSet<Note> Notes => Set<Note>();

    protected override void ConfigureModel(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
}
