using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.MySql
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
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ai_behavior_events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Type = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false),
                    Subject = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: true),
                    PostKind = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    OccurredAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_behavior_events", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ai_behavior_preferences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    OptedOut = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_behavior_preferences", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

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
