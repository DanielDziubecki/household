using Microsoft.EntityFrameworkCore.Migrations;

namespace Household.Web.Data.Migrations;

public partial class AddPgvectorSearchChunks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS vector");
        migrationBuilder.CreateTable(
            name: "ask_search_chunks",
            columns: table => new
            {
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                Field = table.Column<int>(type: "integer", nullable: false),
                Ordinal = table.Column<int>(type: "integer", nullable: false),
                Freshness = table.Column<byte[]>(type: "bytea", nullable: false),
                Model = table.Column<string>(type: "text", nullable: false),
                Embedding = table.Column<string>(type: "vector", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ask_search_chunks", row => new { row.SourceId, row.Field, row.Ordinal });
                table.ForeignKey("FK_ask_search_chunks_sources_SourceId", row => row.SourceId, "sources", "Id", onDelete: ReferentialAction.Cascade);
            });
    }

    // The extension might have been installed before this migration or be used by other tables.
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "ask_search_chunks");
}
