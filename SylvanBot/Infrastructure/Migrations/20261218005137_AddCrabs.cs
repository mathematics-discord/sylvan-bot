using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261218005137_AddCrabs : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "crab_players",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                UserId = table.Column<long>(type: "bigint", nullable: false),
                LastInvokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                PersonalBest = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_crab_players", x => new { x.GuildId, x.UserId });
            });

        migrationBuilder.CreateTable(
            name: "crab_settings",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                ChannelId = table.Column<long>(type: "bigint", nullable: false),
                MessageId = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_crab_settings", x => x.GuildId);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "crab_players");

        migrationBuilder.DropTable(
            name: "crab_settings");
    }
}
