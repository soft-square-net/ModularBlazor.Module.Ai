using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class TrainingAndAdapters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "adapters",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Capability = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    BaseModel = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    ServingModel = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    DatasetId = table.Column<int>(type: "integer", nullable: false),
                    DatasetVersion = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    RolloutPercent = table.Column<int>(type: "integer", nullable: false),
                    PreviousAdapterId = table.Column<int>(type: "integer", nullable: true),
                    PreviousModel = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    RegisteredBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RegisteredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PromotedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_adapters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eval_runs",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AdapterId = table.Column<int>(type: "integer", nullable: false),
                    Role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Model = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    EvalSet = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    EvalSetHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Scores = table.Column<string>(type: "text", nullable: false),
                    ReportedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eval_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "training_datasets",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Capability = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ConsentLevel = table.Column<int>(type: "integer", nullable: false),
                    RecordCount = table.Column<int>(type: "integer", nullable: false),
                    Manifest = table.Column<string>(type: "text", nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_training_datasets", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_adapters_TenantId",
                schema: "ai",
                table: "adapters",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_adapters_TenantId_Capability_Status",
                schema: "ai",
                table: "adapters",
                columns: new[] { "TenantId", "Capability", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_adapters_TenantId_ServingModel",
                schema: "ai",
                table: "adapters",
                columns: new[] { "TenantId", "ServingModel" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_eval_runs_TenantId",
                schema: "ai",
                table: "eval_runs",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_eval_runs_TenantId_AdapterId_Role",
                schema: "ai",
                table: "eval_runs",
                columns: new[] { "TenantId", "AdapterId", "Role" });

            migrationBuilder.CreateIndex(
                name: "IX_training_datasets_TenantId",
                schema: "ai",
                table: "training_datasets",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_training_datasets_TenantId_Capability_Version",
                schema: "ai",
                table: "training_datasets",
                columns: new[] { "TenantId", "Capability", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "adapters",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "eval_runs",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "training_datasets",
                schema: "ai");
        }
    }
}
