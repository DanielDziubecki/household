using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Household.Web.Data.Migrations;

/// <inheritdoc />
public partial class AddPaymentPaidStatus : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsPaid",
            table: "payments",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsPaid",
            table: "payments");
    }
}
