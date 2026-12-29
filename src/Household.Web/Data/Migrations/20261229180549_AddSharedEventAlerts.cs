using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddSharedEventAlerts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SharedEventAlertClaimedAt",
            table: "sources",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "VerifiedEmail",
            table: "push_subscriptions",
            type: "text",
            nullable: true);

        migrationBuilder.Sql("""
            UPDATE sources AS s SET "SharedEventAlertClaimedAt" = CURRENT_TIMESTAMP
            WHERE s."IsShared" AND EXISTS (
                SELECT 1 FROM events AS e WHERE e."SourceId" = s."Id" AND e."Date" IS NOT NULL
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "SharedEventAlertClaimedAt", table: "sources");
        migrationBuilder.DropColumn(name: "VerifiedEmail", table: "push_subscriptions");
    }
}
