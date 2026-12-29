using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Household.Web.Data.Migrations;

/// <inheritdoc />
public partial class AddMailboxConnections : Migration
{
    private static readonly string[] OwnerAndPurpose = ["Owner", "Purpose"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "mailbox_connections",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Owner = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                Purpose = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                ProtectedCredential = table.Column<byte[]>(type: "bytea", nullable: false),
                ConnectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                AccessLostAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_mailbox_connections", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "gmail_proof_checks",
            columns: table => new
            {
                ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                NextCheckAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                LastReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastReadCount = table.Column<int>(type: "integer", nullable: true),
                LastFailedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_gmail_proof_checks", x => x.ConnectionId);
                table.ForeignKey(
                    name: "FK_gmail_proof_checks_mailbox_connections_ConnectionId",
                    column: x => x.ConnectionId,
                    principalTable: "mailbox_connections",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_mailbox_connections_Owner_Purpose",
            table: "mailbox_connections",
            columns: OwnerAndPurpose,
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "gmail_proof_checks");

        migrationBuilder.DropTable(
            name: "mailbox_connections");
    }
}
