using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddAskUsage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ask_usage",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Day = table.Column<DateOnly>(type: "date", nullable: false),
                Operation = table.Column<int>(type: "integer", nullable: false),
                ReportedCost = table.Column<decimal>(type: "numeric", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ask_usage", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_ask_usage_Operation_Day",
            table: "ask_usage",
            columns: ["Operation", "Day"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "ask_usage");
}
