using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.SqlServer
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
                type: "decimal(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                schema: "ai",
                table: "usage",
                type: "nvarchar(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Trigger",
                schema: "ai",
                table: "usage",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "route");

            migrationBuilder.AddColumn<string>(
                name: "AllowedRegions",
                schema: "ai",
                table: "settings",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "LearnFromFeedback",
                schema: "ai",
                table: "settings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "TrainingConsent",
                schema: "ai",
                table: "settings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                schema: "ai",
                table: "providers",
                type: "nvarchar(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "USD");

            migrationBuilder.AddColumn<decimal>(
                name: "InputPricePerMillion",
                schema: "ai",
                table: "providers",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OutputPricePerMillion",
                schema: "ai",
                table: "providers",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "feedback",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TenantId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    JobId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    PatchId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Capability = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Target = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    PostKind = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    Culture = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    InputHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    InputSummary = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false),
                    Draft = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Final = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Disposition = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ServedBy = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    External = table.Column<bool>(type: "bit", nullable: false),
                    ConsentAtCapture = table.Column<int>(type: "int", nullable: false),
                    CapturedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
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
