using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class FeedbackAndEscalation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Cost",
                schema: "ai",
                table: "usage",
                type: "numeric(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                schema: "ai",
                table: "usage",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Trigger",
                schema: "ai",
                table: "usage",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "route");

            migrationBuilder.AddColumn<string>(
                name: "AllowedRegions",
                schema: "ai",
                table: "settings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "LearnFromFeedback",
                schema: "ai",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "TrainingConsent",
                schema: "ai",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                schema: "ai",
                table: "providers",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "USD");

            migrationBuilder.AddColumn<decimal>(
                name: "InputPricePerMillion",
                schema: "ai",
                table: "providers",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OutputPricePerMillion",
                schema: "ai",
                table: "providers",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "feedback",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    JobId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PatchId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Capability = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Target = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PostKind = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Culture = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    InputHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    InputSummary = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    Draft = table.Column<string>(type: "text", nullable: false),
                    Final = table.Column<string>(type: "text", nullable: true),
                    Disposition = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ServedBy = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    External = table.Column<bool>(type: "boolean", nullable: false),
                    ConsentAtCapture = table.Column<int>(type: "integer", nullable: false),
                    CapturedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_feedback", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_feedback_ExpiresAt",
                schema: "ai",
                table: "feedback",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_feedback_TenantId",
                schema: "ai",
                table: "feedback",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_feedback_TenantId_Capability_Target_Culture_CapturedAt",
                schema: "ai",
                table: "feedback",
                columns: new[] { "TenantId", "Capability", "Target", "Culture", "CapturedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_feedback_TenantId_JobId_PatchId",
                schema: "ai",
                table: "feedback",
                columns: new[] { "TenantId", "JobId", "PatchId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "feedback",
                schema: "ai");

            migrationBuilder.DropColumn(
                name: "Cost",
                schema: "ai",
                table: "usage");

            migrationBuilder.DropColumn(
                name: "Currency",
                schema: "ai",
                table: "usage");

            migrationBuilder.DropColumn(
                name: "Trigger",
                schema: "ai",
                table: "usage");

            migrationBuilder.DropColumn(
                name: "AllowedRegions",
                schema: "ai",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "LearnFromFeedback",
                schema: "ai",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "TrainingConsent",
                schema: "ai",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "Currency",
                schema: "ai",
                table: "providers");

            migrationBuilder.DropColumn(
                name: "InputPricePerMillion",
                schema: "ai",
                table: "providers");

            migrationBuilder.DropColumn(
                name: "OutputPricePerMillion",
                schema: "ai",
                table: "providers");
        }
    }
}
