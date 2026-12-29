using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddSourceOwnership : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "OwnerKey",
            table: "sources",
            type: "text",
            nullable: false,
            defaultValue: "legacy-owner");

        migrationBuilder.AddColumn<bool>(
            name: "IsShared",
            table: "sources",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "OwnerKey", table: "sources");
        migrationBuilder.DropColumn(name: "IsShared", table: "sources");
    }
}
