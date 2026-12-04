using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class FormatProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "format_proposals",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PatchId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    JobId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    PostKind = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    FieldVersion = table.Column<int>(type: "integer", nullable: false),
                    DisplayKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Culture = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Device = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    PostId = table.Column<int>(type: "integer", nullable: true),
                    Features = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Examples = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ServedBy = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Valid = table.Column<bool>(type: "boolean", nullable: false),
                    Repairs = table.Column<int>(type: "integer", nullable: false),
                    ProposedTrees = table.Column<string>(type: "text", nullable: false),
                    SavedTrees = table.Column<string>(type: "text", nullable: true),
                    ProposedNodes = table.Column<int>(type: "integer", nullable: false),
                    ChangedNodes = table.Column<int>(type: "integer", nullable: true),
                    Disposition = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_format_proposals", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_format_proposals_TenantId",
                schema: "ai",
                table: "format_proposals",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_format_proposals_TenantId_PatchId",
                schema: "ai",
                table: "format_proposals",
                columns: new[] { "TenantId", "PatchId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_format_proposals_TenantId_PostKind_CreatedAt",
                schema: "ai",
                table: "format_proposals",
                columns: new[] { "TenantId", "PostKind", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "format_proposals",
                schema: "ai");
        }
    }
}
