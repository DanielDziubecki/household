using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Household.Web.Data.Migrations;

/// <inheritdoc />
public partial class PersistTypeCatalog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "approved_types",
            columns: table => new
            {
                NameKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_approved_types", x => x.NameKey);
            });

        migrationBuilder.CreateTable(
            name: "type_suggestions",
            columns: table => new
            {
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                Description = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_type_suggestions", x => x.SourceId);
                table.ForeignKey(
                    name: "FK_type_suggestions_item_facts_SourceId",
                    column: x => x.SourceId,
                    principalTable: "item_facts",
                    principalColumn: "SourceId",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The old schema cannot store these; do not silently discard them on downgrade.
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM approved_types) OR EXISTS (SELECT 1 FROM type_suggestions) THEN
                    RAISE EXCEPTION 'Cannot downgrade while approved types or type suggestions exist.';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "approved_types");

        migrationBuilder.DropTable(
            name: "type_suggestions");
    }
}
