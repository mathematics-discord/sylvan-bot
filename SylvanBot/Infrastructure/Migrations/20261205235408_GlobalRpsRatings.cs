using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261205235408_GlobalRpsRatings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "rps_players");
        migrationBuilder.CreateTable(
            name: "rps_players",
            columns: table => new
            {
                UserId = table.Column<long>(type: "bigint", nullable: false),
                Rating = table.Column<int>(type: "integer", nullable: false),
                Games = table.Column<int>(type: "integer", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_rps_players", row => row.UserId));
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "rps_players");
        migrationBuilder.CreateTable(
            name: "rps_players",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                UserId = table.Column<long>(type: "bigint", nullable: false),
                Rating = table.Column<int>(type: "integer", nullable: false),
                Games = table.Column<int>(type: "integer", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_rps_players", row => new { row.GuildId, row.UserId }));
    }
}
