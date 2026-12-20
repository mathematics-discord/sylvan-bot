using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220161848_NavalEstablishment : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "Active",
            table: "crabs",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<long>(
            name: "Adjustment",
            table: "crabs",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<long>(
            name: "GrandFlotillaCommands",
            table: "crabs",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<long>(
            name: "GrandShipCommands",
            table: "crabs",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<long>(
            name: "GrandSquadronCommands",
            table: "crabs",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<long>(
            name: "GrandTaskGroupCommands",
            table: "crabs",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "OfferExpiresUtc",
            table: "crabs",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "OfferId",
            table: "crabs",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ActVersion",
            table: "crab_settings",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "GazetteRoleCreation",
            table: "crab_settings",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "GazetteRoleId",
            table: "crab_settings",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Proclamation",
            table: "crab_settings",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Watches",
            table: "crab_settings",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "BestDistinction",
            table: "crab_players",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "BestNavySize",
            table: "crab_players",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "BestScoringVersion",
            table: "crab_players",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "crab_gazette_subscribers",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                UserId = table.Column<long>(type: "bigint", nullable: false),
                Subscribed = table.Column<bool>(type: "boolean", nullable: false),
                Revision = table.Column<long>(type: "bigint", nullable: false),
                AppliedRoleId = table.Column<long>(type: "bigint", nullable: true),
                Absent = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_crab_gazette_subscribers", x => new { x.GuildId, x.UserId });
            });

        migrationBuilder.AddCheckConstraint(
            name: "CK_crabs_adjustment",
            table: "crabs",
            sql: "\"Adjustment\" >= 0 AND (\"Active\" OR \"Adjustment\" = 0)\nAND \"CareerHigh\" BETWEEN -1 AND 10 AND (NOT \"Active\" OR \"CareerHigh\" >= 0)");

        migrationBuilder.AddCheckConstraint(
            name: "CK_crabs_bounds",
            table: "crabs",
            sql: "\"ServiceNumber\" BETWEEN 1 AND 5000 AND \"TiePosition\" BETWEEN 1 AND 5000");

        migrationBuilder.AddCheckConstraint(
            name: "CK_crabs_offer",
            table: "crabs",
            sql: "(\"OfferId\" IS NULL) = (\"OfferExpiresUtc\" IS NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "CK_crab_players_distinction",
            table: "crab_players",
            sql: "\"BestDistinction\" BETWEEN 0 AND 200000");

        migrationBuilder.AddCheckConstraint(
            name: "CK_crab_players_population",
            table: "crab_players",
            sql: "(\"BestScoringVersion\" = 0 AND \"BestNavySize\" IS NULL AND \"BestDistinction\" IS NULL)\nOR (\"BestScoringVersion\" IN (1, 2) AND \"BestNavySize\" IS NOT NULL\n    AND (\"BestScoringVersion\" = 2 OR \"BestNavySize\" = 5000)\n    AND \"BestNavySize\" BETWEEN 200 AND 5000 AND \"PersonalBest\" BETWEEN 1 AND \"BestNavySize\"\n    AND \"BestCp\" > 0 AND \"BestPositionSum\" IS NOT NULL AND \"BestAchievedAtUtc\" IS NOT NULL\n    AND (\"PersonalBest\" = 1) = (\"BestDistinction\" IS NULL))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("A downgrade would discard service, circulation, and Order 02 receipts. Follow the Crabs runbook.");
}
