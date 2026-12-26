using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261226183059_SimplifyModMailResolution : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CloseAfterHours",
            table: "sylvan_mail_settings");

        migrationBuilder.DropColumn(
            name: "Closed",
            table: "sylvan_mail_conversations");

        migrationBuilder.DropColumn(
            name: "ClosesAt",
            table: "sylvan_mail_conversations");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "CloseAfterHours",
            table: "sylvan_mail_settings",
            type: "integer",
            nullable: false,
            defaultValue: 24);

        migrationBuilder.AddColumn<bool>(
            name: "Closed",
            table: "sylvan_mail_conversations",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ClosesAt",
            table: "sylvan_mail_conversations",
            type: "timestamp with time zone",
            nullable: true);
    }
}
