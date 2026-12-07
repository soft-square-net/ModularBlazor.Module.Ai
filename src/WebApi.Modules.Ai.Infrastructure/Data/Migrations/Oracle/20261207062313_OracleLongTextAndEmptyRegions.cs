using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations.Oracle
{
    /// <summary>
    /// Oracle only. Long text moves from NVARCHAR2(2000) to NCLOB: a dataset's pairs and manifest, feedback values and page-format
    /// trees (all of them can pass 2000 characters, and a dataset did not fit at all). Oracle cannot ALTER a NVARCHAR2 column to
    /// NCLOB (ORA-22858), so each one is copied through a new column. And <c>ai_settings.AllowedRegions</c> takes NULL: Oracle
    /// stores '' (no region rule, the default) as NULL, so saving the settings failed.
    /// </summary>
    public partial class OracleLongTextAndEmptyRegions : Migration
    {
        private static readonly (string Table, string Column, bool Required)[] LongText =
        [
            ("ai_training_datasets", "Manifest", true),
            ("ai_training_datasets", "Content", true),
            ("ai_format_proposals", "SavedTrees", false),
            ("ai_format_proposals", "ProposedTrees", true),
            ("ai_feedback", "Final", false),
            ("ai_feedback", "Draft", true),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, column, required) in LongText)
                Retype(migrationBuilder, table, column, "NCLOB", $"\"{column}\"", required);

            migrationBuilder.AlterColumn<string>(
                name: "AllowedRegions",
                table: "ai_settings",
                type: "NVARCHAR2(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "NVARCHAR2(200)",
                oldMaxLength: 200);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Back to 2000 characters: longer text is cut (EF warned that the way down may lose data).
            foreach (var (table, column, required) in LongText)
                Retype(migrationBuilder, table, column, "NVARCHAR2(2000)", $"DBMS_LOB.SUBSTR(\"{column}\", 2000, 1)", required);

            // The old column refused NULL, which is how Oracle stores ''. A single space keeps the row valid and fails closed:
            // it names no region, so no external provider qualifies until an admin saves the regions again.
            migrationBuilder.Sql("UPDATE \"ai_settings\" SET \"AllowedRegions\" = ' ' WHERE \"AllowedRegions\" IS NULL");
            migrationBuilder.AlterColumn<string>(
                name: "AllowedRegions",
                table: "ai_settings",
                type: "NVARCHAR2(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "NVARCHAR2(200)",
                oldMaxLength: 200,
                oldNullable: true);
        }

        /// <summary>A column to <paramref name="type"/> through a new one: add, copy, drop the old, rename, then NOT NULL if it had it.</summary>
        private static void Retype(MigrationBuilder migrationBuilder, string table, string column, string type, string copy, bool required)
        {
            var temp = column + "_new";
            migrationBuilder.Sql($"ALTER TABLE \"{table}\" ADD (\"{temp}\" {type})");
            migrationBuilder.Sql($"UPDATE \"{table}\" SET \"{temp}\" = {copy}");
            migrationBuilder.Sql($"ALTER TABLE \"{table}\" DROP COLUMN \"{column}\"");
            migrationBuilder.Sql($"ALTER TABLE \"{table}\" RENAME COLUMN \"{temp}\" TO \"{column}\"");
            if (required) migrationBuilder.Sql($"ALTER TABLE \"{table}\" MODIFY (\"{column}\" NOT NULL)");
        }
    }
}
