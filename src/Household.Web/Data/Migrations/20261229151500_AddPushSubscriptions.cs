using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddPushSubscriptions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable(
            name: "push_subscriptions",
            columns: table => new
            {
                Endpoint = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                AccountKey = table.Column<string>(type: "text", nullable: false),
                P256dh = table.Column<string>(type: "text", nullable: false),
                Auth = table.Column<string>(type: "text", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_push_subscriptions", row => row.Endpoint));

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "push_subscriptions");
}
