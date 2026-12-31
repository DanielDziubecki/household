using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

/// <inheritdoc />
public partial class AddAskFileText : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ask_file_replaced_values",
            columns: table => new
            {
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<int>(type: "integer", nullable: false),
                Text = table.Column<string>(type: "text", nullable: false),
                Qualifier = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ask_file_replaced_values", x => new { x.SourceId, x.Kind, x.Text, x.Qualifier });
                table.ForeignKey(
                    name: "FK_ask_file_replaced_values_sources_SourceId",
                    column: x => x.SourceId,
                    principalTable: "sources",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ask_file_texts",
            columns: table => new
            {
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                Outcome = table.Column<string>(type: "text", nullable: false),
                Text = table.Column<string>(type: "text", nullable: true),
                DeferredDay = table.Column<DateOnly>(type: "date", nullable: true),
                ClaimId = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ask_file_texts", x => x.SourceId);
                table.ForeignKey(
                    name: "FK_ask_file_texts_sources_SourceId",
                    column: x => x.SourceId,
                    principalTable: "sources",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ask_file_replaced_values");
        migrationBuilder.DropTable(name: "ask_file_texts");
    }
}
