using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddSavedAnswers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "saved_answer_citations",
            columns: table => new
            {
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                OriginalId = table.Column<Guid>(type: "uuid", nullable: false),
                Field = table.Column<string>(type: "text", nullable: false),
                CurrentFields = table.Column<bool>(type: "boolean", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_saved_answer_citations", x => new { x.SourceId, x.Position });
                table.ForeignKey("FK_saved_answer_citations_sources_SourceId", x => x.SourceId, "sources", "Id", onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "saved_answer_citations");
}
