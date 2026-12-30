using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddLinkNotePageSnapshot : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "LinkAddress", table: "sources", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>(name: "PageOutcome", table: "sources", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>(name: "PageText", table: "sources", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>(name: "PageFailure", table: "sources", type: "text", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "PageFailure", table: "sources");
        migrationBuilder.DropColumn(name: "PageText", table: "sources");
        migrationBuilder.DropColumn(name: "PageOutcome", table: "sources");
        migrationBuilder.DropColumn(name: "LinkAddress", table: "sources");
    }
}
