using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217001447_AddStaffPolls : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "polls",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                ChannelId = table.Column<long>(type: "bigint", nullable: false),
                MessageId = table.Column<long>(type: "bigint", nullable: false),
                AuthorId = table.Column<long>(type: "bigint", nullable: false),
                Type = table.Column<int>(type: "integer", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Question = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_polls", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "poll_votes",
            columns: table => new
            {
                PollId = table.Column<int>(type: "integer", nullable: false),
                UserId = table.Column<long>(type: "bigint", nullable: false),
                Choice = table.Column<int>(type: "integer", nullable: false),
                VotedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Comment = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_poll_votes", x => new { x.PollId, x.UserId });
                table.ForeignKey(
                    name: "FK_poll_votes_polls_PollId",
                    column: x => x.PollId,
                    principalTable: "polls",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_polls_MessageId",
            table: "polls",
            column: "MessageId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_polls_Status",
            table: "polls",
            column: "Status");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "poll_votes");

        migrationBuilder.DropTable(
            name: "polls");
    }
}
