using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261206002532_RemoveRpsCardSearch : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "NextSearchAt",
            table: "rps_matches");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "NextSearchAt",
            table: "rps_matches",
            type: "timestamp with time zone",
            nullable: true);
    }
}
