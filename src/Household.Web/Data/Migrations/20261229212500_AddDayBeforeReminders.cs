using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddDayBeforeReminders : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "RemindersEnabled",
            table: "push_subscriptions",
            type: "boolean",
            nullable: false,
            defaultValue: true);

        migrationBuilder.CreateTable(
            name: "reminder_claims",
            columns: table => new
            {
                AccountKey = table.Column<string>(type: "text", nullable: false),
                SendDate = table.Column<DateOnly>(type: "date", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_reminder_claims", claim => new { claim.AccountKey, claim.SendDate }));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "reminder_claims");
        migrationBuilder.DropColumn(name: "RemindersEnabled", table: "push_subscriptions");
    }
}
