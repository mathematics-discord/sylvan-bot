using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129190157_GenerateTicketNumbers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<long>(
            name: "Number",
            table: "tickets",
            type: "bigint",
            nullable: false,
            defaultValueSql: "nextval('ticket_numbers')",
            oldClrType: typeof(long),
            oldType: "bigint");

        // Imported tickets can have explicit numbers. Preserve them and any numbers already allocated.
        migrationBuilder.Sql("""
            SELECT setval('ticket_numbers', MAX("Number"))
            FROM tickets
            HAVING MAX("Number") >= (SELECT last_value FROM ticket_numbers);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<long>(
            name: "Number",
            table: "tickets",
            type: "bigint",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "bigint",
            oldDefaultValueSql: "nextval('ticket_numbers')");
    }
}
