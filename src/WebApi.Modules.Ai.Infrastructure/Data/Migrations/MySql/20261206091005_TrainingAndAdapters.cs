using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class TrainingAndAdapters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_adapters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Capability = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    BaseModel = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false),
                    ServingModel = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false),
                    DatasetId = table.Column<int>(type: "int", nullable: false),
                    DatasetVersion = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RolloutPercent = table.Column<int>(type: "int", nullable: false),
                    PreviousAdapterId = table.Column<int>(type: "int", nullable: true),
                    PreviousModel = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: true),
                    RegisteredBy = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    RegisteredAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    PromotedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    RetiredAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_adapters", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ai_eval_runs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    AdapterId = table.Column<int>(type: "int", nullable: false),
                    Role = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    Model = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false),
                    EvalSet = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false),
                    EvalSetHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Scores = table.Column<string>(type: "longtext", nullable: false),
                    ReportedBy = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_eval_runs", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ai_training_datasets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Capability = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    ConsentLevel = table.Column<int>(type: "int", nullable: false),
                    RecordCount = table.Column<int>(type: "int", nullable: false),
                    Manifest = table.Column<string>(type: "longtext", nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Content = table.Column<string>(type: "longtext", nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_training_datasets", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ai_adapters_TenantId",
                table: "ai_adapters",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_adapters_TenantId_Capability_Status",
                table: "ai_adapters",
                columns: new[] { "TenantId", "Capability", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_adapters_TenantId_ServingModel",
                table: "ai_adapters",
                columns: new[] { "TenantId", "ServingModel" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ai_eval_runs_TenantId",
                table: "ai_eval_runs",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_eval_runs_TenantId_AdapterId_Role",
                table: "ai_eval_runs",
                columns: new[] { "TenantId", "AdapterId", "Role" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_training_datasets_TenantId",
                table: "ai_training_datasets",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_training_datasets_TenantId_Capability_Version",
                table: "ai_training_datasets",
                columns: new[] { "TenantId", "Capability", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_adapters");

            migrationBuilder.DropTable(
                name: "ai_eval_runs");

            migrationBuilder.DropTable(
                name: "ai_training_datasets");
        }
    }
}
