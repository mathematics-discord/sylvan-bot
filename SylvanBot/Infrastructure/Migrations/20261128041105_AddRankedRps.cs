using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128041105_AddRankedRps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "rps_matches",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false),
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                ChannelId = table.Column<long>(type: "bigint", nullable: false),
                MessageId = table.Column<long>(type: "bigint", nullable: true),
                ChallengerName = table.Column<string>(type: "text", nullable: false),
                ChallengerId = table.Column<long>(type: "bigint", nullable: false),
                ChallengerMove = table.Column<int>(type: "integer", nullable: false),
                OpeningRating = table.Column<int>(type: "integer", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                NextSearchAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Status = table.Column<int>(type: "integer", nullable: false),
                OpponentId = table.Column<long>(type: "bigint", nullable: true),
                OpponentName = table.Column<string>(type: "text", nullable: true),
                OpponentMove = table.Column<int>(type: "integer", nullable: true),
                ChallengerBefore = table.Column<int>(type: "integer", nullable: false),
                OpponentBefore = table.Column<int>(type: "integer", nullable: false),
                Change = table.Column<int>(type: "integer", nullable: false),
                CardClosed = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rps_matches", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "rps_players",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                UserId = table.Column<long>(type: "bigint", nullable: false),
                Rating = table.Column<int>(type: "integer", nullable: false),
                Games = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rps_players", x => new { x.GuildId, x.UserId });
            });

        migrationBuilder.CreateIndex(
            name: "IX_rps_matches_CardClosed_Status_ExpiresAt",
            table: "rps_matches",
            columns: new[] { "CardClosed", "Status", "ExpiresAt" });

        migrationBuilder.CreateIndex(
            name: "IX_rps_matches_GuildId_ChallengerId_Status",
            table: "rps_matches",
            columns: new[] { "GuildId", "ChallengerId", "Status" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "rps_matches");

        migrationBuilder.DropTable(
            name: "rps_players");
    }
}
