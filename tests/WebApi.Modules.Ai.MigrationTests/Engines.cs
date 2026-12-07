using DotNet.Testcontainers.Containers;
using soft.square.net.WebApi.Data;
using Testcontainers.MsSql;
using Testcontainers.MySql;
using Testcontainers.Oracle;
using Testcontainers.PostgreSql;

namespace soft.square.net.WebApi.Modules.Ai.MigrationTests;

public sealed class PostgreSqlMigrations : MigrationHarness
{
    protected override DatabaseProvider Provider => DatabaseProvider.PostgreSql;
    protected override string OfflineConnection => "Host=localhost;Database=ai_tests";
    protected override IDatabaseContainer CreateContainer() => new PostgreSqlBuilder("postgres:17").Build();
}

public sealed class SqlServerMigrations : MigrationHarness
{
    protected override DatabaseProvider Provider => DatabaseProvider.SqlServer;
    protected override string OfflineConnection => "Server=localhost;Database=ai_tests;TrustServerCertificate=true";
    protected override IDatabaseContainer CreateContainer() => new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
}

public sealed class MySqlMigrations : MigrationHarness
{
    protected override DatabaseProvider Provider => DatabaseProvider.MySql;
    protected override string OfflineConnection => "Server=localhost;Database=ai_tests;User ID=test;Password=test";
    protected override IDatabaseContainer CreateContainer() => new MySqlBuilder("mysql:8.4").Build();
}

public sealed class OracleMigrations : MigrationHarness
{
    protected override DatabaseProvider Provider => DatabaseProvider.Oracle;
    protected override string OfflineConnection => "User Id=test;Password=test;Data Source=localhost:1521/FREEPDB1";
    protected override IDatabaseContainer CreateContainer() => new OracleBuilder("gvenzl/oracle-free:23-slim").Build();
}
