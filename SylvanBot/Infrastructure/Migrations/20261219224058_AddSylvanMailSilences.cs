using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219224058_AddSylvanMailSilences : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "sylvan_mail_silences",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                UserId = table.Column<long>(type: "bigint", nullable: false),
                StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sylvan_mail_silences", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_sylvan_mail_silences_EndedAt_ExpiresAt",
            table: "sylvan_mail_silences",
            columns: new[] { "EndedAt", "ExpiresAt" });

        migrationBuilder.CreateIndex(
            name: "IX_sylvan_mail_silences_GuildId_UserId_StartedAt",
            table: "sylvan_mail_silences",
            columns: new[] { "GuildId", "UserId", "StartedAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "sylvan_mail_silences");
    }
}
