using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class BehaviorEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "TrackBehavior",
                schema: "ai",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "behavior_events",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Subject = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    PostKind = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_behavior_events", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "behavior_preferences",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    OptedOut = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_behavior_preferences", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_behavior_events_ExpiresAt",
                schema: "ai",
                table: "behavior_events",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_behavior_events_TenantId",
                schema: "ai",
                table: "behavior_events",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_behavior_events_TenantId_UserId_OccurredAt",
                schema: "ai",
                table: "behavior_events",
                columns: new[] { "TenantId", "UserId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_behavior_preferences_TenantId",
                schema: "ai",
                table: "behavior_preferences",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_behavior_preferences_TenantId_UserId",
                schema: "ai",
                table: "behavior_preferences",
                columns: new[] { "TenantId", "UserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "behavior_events",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "behavior_preferences",
                schema: "ai");

            migrationBuilder.DropColumn(
                name: "TrackBehavior",
                schema: "ai",
                table: "settings");
        }
    }
}
