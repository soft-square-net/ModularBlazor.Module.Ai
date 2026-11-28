using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.Oracle
{
    /// <inheritdoc />
    public partial class InitialAi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_providers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "NUMBER(10)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    Endpoint = table.Column<string>(type: "NVARCHAR2(500)", maxLength: 500, nullable: false),
                    Region = table.Column<string>(type: "NVARCHAR2(50)", maxLength: 50, nullable: true),
                    ChatModel = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    StructuredModel = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    Enabled = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    ProtectedSecret = table.Column<string>(type: "NCLOB", maxLength: 4000, nullable: true),
                    SecretHint = table.Column<string>(type: "NVARCHAR2(8)", maxLength: 8, nullable: true),
                    SecretSetAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: true),
                    CreatedBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_providers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "NUMBER(10)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    LocalOnly = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    MonthlyExternalTokenBudget = table.Column<long>(type: "NUMBER(19)", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false),
                    UpdatedBy = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    Version = table.Column<int>(type: "NUMBER(10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_settings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_usage",
                columns: table => new
                {
                    Id = table.Column<long>(type: "NUMBER(19)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    TenantId = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: false),
                    Capability = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    ProviderKind = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    ProviderId = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    Model = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    External = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    InputTokens = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    OutputTokens = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    DurationMs = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    Outcome = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "TIMESTAMP(7) WITH TIME ZONE", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_usage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_capability_policies",
                columns: table => new
                {
                    Id = table.Column<int>(type: "NUMBER(10)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    AiSettingsId = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    Capability = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    Mode = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LocalProviderId = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    ExternalProviderId = table.Column<int>(type: "NUMBER(10)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_capability_policies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ai_capability_policies_ai_settings_AiSettingsId",
                        column: x => x.AiSettingsId,
                        principalTable: "ai_settings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_capability_policies_AiSettingsId_Capability",
                table: "ai_capability_policies",
                columns: new[] { "AiSettingsId", "Capability" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ai_providers_TenantId",
                table: "ai_providers",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_providers_TenantId_Name",
                table: "ai_providers",
                columns: new[] { "TenantId", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_settings_TenantId",
                table: "ai_settings",
                column: "TenantId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ai_usage_TenantId",
                table: "ai_usage",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_usage_TenantId_At",
                table: "ai_usage",
                columns: new[] { "TenantId", "At" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_capability_policies");

            migrationBuilder.DropTable(
                name: "ai_providers");

            migrationBuilder.DropTable(
                name: "ai_usage");

            migrationBuilder.DropTable(
                name: "ai_settings");
        }
    }
}
