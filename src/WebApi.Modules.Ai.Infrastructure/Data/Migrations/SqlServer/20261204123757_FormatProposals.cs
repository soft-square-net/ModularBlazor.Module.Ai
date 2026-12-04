using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.SqlServer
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
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TenantId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PatchId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    JobId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    PostKind = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    FieldVersion = table.Column<int>(type: "int", nullable: false),
                    DisplayKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Culture = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Device = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    PostId = table.Column<int>(type: "int", nullable: true),
                    Features = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Examples = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ServedBy = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Valid = table.Column<bool>(type: "bit", nullable: false),
                    Repairs = table.Column<int>(type: "int", nullable: false),
                    ProposedTrees = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SavedTrees = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ProposedNodes = table.Column<int>(type: "int", nullable: false),
                    ChangedNodes = table.Column<int>(type: "int", nullable: true),
                    Disposition = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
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
