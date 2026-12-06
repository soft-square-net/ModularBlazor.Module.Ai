using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class FeedbackAndEscalation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Cost",
                table: "ai_usage",
                type: "decimal(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "ai_usage",
                type: "varchar(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Trigger",
                table: "ai_usage",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "route");

            migrationBuilder.AddColumn<string>(
                name: "AllowedRegions",
                table: "ai_settings",
                type: "varchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "LearnFromFeedback",
                table: "ai_settings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "TrainingConsent",
                table: "ai_settings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "ai_providers",
                type: "varchar(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "USD");

            migrationBuilder.AddColumn<decimal>(
                name: "InputPricePerMillion",
                table: "ai_providers",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OutputPricePerMillion",
                table: "ai_providers",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ai_feedback",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    JobId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    PatchId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Capability = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    Target = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    PostKind = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    Culture = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    InputHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    InputSummary = table.Column<string>(type: "varchar(600)", maxLength: 600, nullable: false),
                    Draft = table.Column<string>(type: "longtext", nullable: false),
                    Final = table.Column<string>(type: "longtext", nullable: true),
                    Disposition = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    ServedBy = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false),
                    External = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ConsentAtCapture = table.Column<int>(type: "int", nullable: false),
                    CapturedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_feedback", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ai_feedback_ExpiresAt",
                table: "ai_feedback",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_ai_feedback_TenantId",
                table: "ai_feedback",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_feedback_TenantId_Capability_Target_Culture_CapturedAt",
                table: "ai_feedback",
                columns: new[] { "TenantId", "Capability", "Target", "Culture", "CapturedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_feedback_TenantId_JobId_PatchId",
                table: "ai_feedback",
                columns: new[] { "TenantId", "JobId", "PatchId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_feedback");

            migrationBuilder.DropColumn(
                name: "Cost",
                table: "ai_usage");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "ai_usage");

            migrationBuilder.DropColumn(
                name: "Trigger",
                table: "ai_usage");

            migrationBuilder.DropColumn(
                name: "AllowedRegions",
                table: "ai_settings");

            migrationBuilder.DropColumn(
                name: "LearnFromFeedback",
                table: "ai_settings");

            migrationBuilder.DropColumn(
                name: "TrainingConsent",
                table: "ai_settings");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "ai_providers");

            migrationBuilder.DropColumn(
                name: "InputPricePerMillion",
                table: "ai_providers");

            migrationBuilder.DropColumn(
                name: "OutputPricePerMillion",
                table: "ai_providers");
        }
    }
}
