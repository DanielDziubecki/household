using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddEventEndDate : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<DateOnly>(name: "EndDate", table: "events", type: "date", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "EndDate", table: "events");
}
