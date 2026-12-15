using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261208000000_AddRapidEditSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "EditWindowSeconds",
            table: "ImageSpamSettings",
            type: "integer",
            nullable: false,
            defaultValue: 4);
        migrationBuilder.AddColumn<int>(
            name: "EditedMessageCount",
            table: "ImageSpamSettings",
            type: "integer",
            nullable: false,
            defaultValue: 3);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "EditWindowSeconds", table: "ImageSpamSettings");
        migrationBuilder.DropColumn(name: "EditedMessageCount", table: "ImageSpamSettings");
    }
}
