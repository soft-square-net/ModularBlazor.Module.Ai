using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.Oracle
{
    /// <inheritdoc />
    public partial class BehaviorEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "TrackBehavior",
                table: "ai_settings",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ai_behavior_events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "NUMBER(19)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    Type = table.Column<string>(type: "NVARCHAR2(24)", maxLength: 24, nullable: false),
                    Subject = table.Column<string>(type: "NVARCHAR2(24)", maxLength: 24, nullable: true),
                    PostKind = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_behavior_events", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_behavior_preferences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "NUMBER(10)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    OptedOut = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_behavior_preferences", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_behavior_events_ExpiresAt",
                table: "ai_behavior_events",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_ai_behavior_events_TenantId",
                table: "ai_behavior_events",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_behavior_events_TenantId_UserId_OccurredAt",
                table: "ai_behavior_events",
                columns: new[] { "TenantId", "UserId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_behavior_preferences_TenantId",
                table: "ai_behavior_preferences",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_behavior_preferences_TenantId_UserId",
                table: "ai_behavior_preferences",
                columns: new[] { "TenantId", "UserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_behavior_events");

            migrationBuilder.DropTable(
                name: "ai_behavior_preferences");

            migrationBuilder.DropColumn(
                name: "TrackBehavior",
                table: "ai_settings");
        }
    }
}
