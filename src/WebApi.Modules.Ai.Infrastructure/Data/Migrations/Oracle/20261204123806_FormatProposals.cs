using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.Oracle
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
                    Id = table.Column<long>(type: "NUMBER(19)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    PatchId = table.Column<string>(type: "NVARCHAR2(32)", maxLength: 32, nullable: false),
                    JobId = table.Column<string>(type: "NVARCHAR2(32)", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    PostKind = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    FieldVersion = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    DisplayKey = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: false),
                    Culture = table.Column<string>(type: "NVARCHAR2(16)", maxLength: 16, nullable: false),
                    Device = table.Column<string>(type: "NVARCHAR2(16)", maxLength: 16, nullable: true),
                    PostId = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    Features = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: false),
                    Examples = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: false),
                    ServedBy = table.Column<string>(type: "NVARCHAR2(160)", maxLength: 160, nullable: false),
                    Valid = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    Repairs = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    ProposedTrees = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    SavedTrees = table.Column<string>(type: "NVARCHAR2(2000)", nullable: true),
                    ProposedNodes = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    ChangedNodes = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    Disposition = table.Column<string>(type: "NVARCHAR2(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_format_proposals", x => x.Id);
                });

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
