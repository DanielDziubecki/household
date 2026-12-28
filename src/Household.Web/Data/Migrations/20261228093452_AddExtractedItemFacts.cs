using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Household.Web.Data.Migrations;

/// <inheritdoc />
public partial class AddExtractedItemFacts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_events",
            table: "events");

        migrationBuilder.AlterColumn<DateOnly>(
            name: "Date",
            table: "events",
            type: "date",
            nullable: true,
            oldClrType: typeof(DateOnly),
            oldType: "date");

        migrationBuilder.AddColumn<Guid>(
            name: "Id",
            table: "events",
            type: "uuid",
            nullable: true);

        // The old event identity was its source ID. Carry it forward before replacing the key.
        migrationBuilder.Sql("UPDATE events SET \"Id\" = \"SourceId\"");
        migrationBuilder.AlterColumn<Guid>(
            name: "Id",
            table: "events",
            type: "uuid",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DateReason",
            table: "events",
            type: "text",
            nullable: true);

        migrationBuilder.AddPrimaryKey(
            name: "PK_events",
            table: "events",
            column: "Id");

        migrationBuilder.CreateTable(
            name: "item_facts",
            columns: table => new
            {
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                TypeName = table.Column<string>(type: "text", nullable: true),
                TypeRejection = table.Column<string>(type: "text", nullable: true),
                Title = table.Column<string>(type: "text", nullable: true),
                Summary = table.Column<string>(type: "text", nullable: true),
                OtherFactsJson = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_item_facts", x => x.SourceId);
                table.ForeignKey(
                    name: "FK_item_facts_sources_SourceId",
                    column: x => x.SourceId,
                    principalTable: "sources",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "payments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                Date = table.Column<DateOnly>(type: "date", nullable: true),
                DateReason = table.Column<string>(type: "text", nullable: true),
                Amount = table.Column<decimal>(type: "numeric", nullable: true),
                Currency = table.Column<string>(type: "text", nullable: true),
                AmountReason = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payments", x => x.Id);
                table.ForeignKey(
                    name: "FK_payments_sources_SourceId",
                    column: x => x.SourceId,
                    principalTable: "sources",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_events_SourceId",
            table: "events",
            column: "SourceId");

        migrationBuilder.CreateIndex(
            name: "IX_payments_SourceId",
            table: "payments",
            column: "SourceId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The old schema cannot store these facts; do not silently discard them on downgrade.
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM item_facts) OR EXISTS (SELECT 1 FROM payments)
                    OR EXISTS (SELECT 1 FROM events WHERE "Id" <> "SourceId" OR "Date" IS NULL OR "DateReason" IS NOT NULL) THEN
                    RAISE EXCEPTION 'Cannot downgrade while extracted item facts exist.';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "item_facts");

        migrationBuilder.DropTable(
            name: "payments");

        migrationBuilder.DropPrimaryKey(
            name: "PK_events",
            table: "events");

        migrationBuilder.DropIndex(
            name: "IX_events_SourceId",
            table: "events");

        migrationBuilder.DropColumn(
            name: "Id",
            table: "events");

        migrationBuilder.DropColumn(
            name: "DateReason",
            table: "events");

        migrationBuilder.AlterColumn<DateOnly>(
            name: "Date",
            table: "events",
            type: "date",
            nullable: false,
            oldClrType: typeof(DateOnly),
            oldType: "date",
            oldNullable: true);

        migrationBuilder.AddPrimaryKey(
            name: "PK_events",
            table: "events",
            column: "SourceId");
    }
}
