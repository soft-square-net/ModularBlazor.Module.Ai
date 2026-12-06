using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Data;

/// <summary>
/// One in-memory SQLite database with the module's model (EnsureCreated, not the per-provider migrations: those are
/// checked with <c>dotnet ef migrations has-pending-model-changes</c>). Each <see cref="For"/> call is a new context,
/// as a new request would get, for the given tenant.
/// </summary>
public sealed class AiDatabase : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly DbContextOptions<AiDbContext> _options;

    public AiDatabase()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AiDbContext>().UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, SqliteDateTimeOffsetCustomizer>().Options;
        using var context = For("acme");
        context.Database.EnsureCreated();
    }

    public AiDbContext For(string? tenantId) => new(_options, new TestTenant(tenantId));

    public void Dispose() => _connection.Dispose();

    /// <summary>
    /// SQLite cannot compare or sort DateTimeOffset (the production engines can), so for these tests every one is stored as a
    /// sortable number: the queries that filter by time (expiry, month) then run on SQLite too.
    /// </summary>
    private sealed class SqliteDateTimeOffsetCustomizer(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
    {
        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
                         .Where(p => p.ClrType == typeof(DateTimeOffset) || p.ClrType == typeof(DateTimeOffset?)))
                property.SetValueConverter(property.ClrType == typeof(DateTimeOffset)
                    ? new DateTimeOffsetToBinaryConverter()
                    : new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTimeOffset?, long?>(
                        v => v == null ? null : v.Value.ToUnixTimeMilliseconds(), v => v == null ? null : DateTimeOffset.FromUnixTimeMilliseconds(v.Value)));
        }
    }

    private sealed class TestTenant(string? id) : ITenantContext
    {
        public TenantInfo? Tenant { get; } = id is null ? null : new TenantInfo(id, id, TenantStatus.Active, [], "", "");
        public string? ResolvedBy => "test";
    }
}
