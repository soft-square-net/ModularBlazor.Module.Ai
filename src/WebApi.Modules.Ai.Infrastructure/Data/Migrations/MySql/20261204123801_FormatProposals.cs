using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class FormatProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_format_proposals",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    TenantId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    PatchId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    JobId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    PostKind = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    FieldVersion = table.Column<int>(type: "int", nullable: false),
                    DisplayKey = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    Culture = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    Device = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: true),
                    PostId = table.Column<int>(type: "int", nullable: true),
                    Features = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    Examples = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    ServedBy = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false),
                    Valid = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Repairs = table.Column<int>(type: "int", nullable: false),
                    ProposedTrees = table.Column<string>(type: "longtext", nullable: false),
                    SavedTrees = table.Column<string>(type: "longtext", nullable: true),
                    ProposedNodes = table.Column<int>(type: "int", nullable: false),
                    ChangedNodes = table.Column<int>(type: "int", nullable: true),
                    Disposition = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_format_proposals", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ai_format_proposals_TenantId",
                table: "ai_format_proposals",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_format_proposals_TenantId_PatchId",
                table: "ai_format_proposals",
                columns: new[] { "TenantId", "PatchId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ai_format_proposals_TenantId_PostKind_CreatedAt",
                table: "ai_format_proposals",
                columns: new[] { "TenantId", "PostKind", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_format_proposals");
        }
    }
}
