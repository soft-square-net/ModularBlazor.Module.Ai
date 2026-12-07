using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.Oracle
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
                    Id = table.Column<int>(type: "NUMBER(10)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Capability = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    BaseModel = table.Column<string>(type: "NVARCHAR2(160)", maxLength: 160, nullable: false),
                    ServingModel = table.Column<string>(type: "NVARCHAR2(160)", maxLength: 160, nullable: false),
                    DatasetId = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    DatasetVersion = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    Status = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    RolloutPercent = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    PreviousAdapterId = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    PreviousModel = table.Column<string>(type: "NVARCHAR2(160)", maxLength: 160, nullable: true),
                    RegisteredBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    RegisteredAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    PromotedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    RetiredAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_adapters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_eval_runs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "NUMBER(10)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    AdapterId = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    Role = table.Column<string>(type: "NVARCHAR2(16)", maxLength: 16, nullable: false),
                    Model = table.Column<string>(type: "NVARCHAR2(160)", maxLength: 160, nullable: false),
                    EvalSet = table.Column<string>(type: "NVARCHAR2(160)", maxLength: 160, nullable: false),
                    EvalSetHash = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Scores = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    ReportedBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_eval_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_training_datasets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "NUMBER(10)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Capability = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    ConsentLevel = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    RecordCount = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    Manifest = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    ContentHash = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Content = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    CreatedBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_training_datasets", x => x.Id);
                });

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
