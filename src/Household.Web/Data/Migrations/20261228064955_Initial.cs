using System;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

/// <inheritdoc />
public partial class Initial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "sources",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Bytes = table.Column<byte[]>(type: "bytea", nullable: true),
                MediaType = table.Column<string>(type: "text", nullable: true),
                Note = table.Column<string>(type: "text", nullable: true),
                IntakeAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sources", x => x.Id);
                table.CheckConstraint("source_has_one_representation", "(\"Bytes\" IS NOT NULL AND \"MediaType\" IS NOT NULL AND \"Note\" IS NULL) OR (\"Bytes\" IS NULL AND \"MediaType\" IS NULL AND \"Note\" IS NOT NULL)");
            });

        migrationBuilder.CreateTable(
            name: "events",
            columns: table => new
            {
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                Date = table.Column<DateOnly>(type: "date", nullable: false),
                Time = table.Column<TimeOnly>(type: "time without time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_events", x => x.SourceId);
                table.ForeignKey(
                    name: "FK_events_sources_SourceId",
                    column: x => x.SourceId,
                    principalTable: "sources",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "events");

        migrationBuilder.DropTable(
            name: "sources");
    }
}
