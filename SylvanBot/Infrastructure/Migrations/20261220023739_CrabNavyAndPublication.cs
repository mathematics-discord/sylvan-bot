using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220023739_CrabNavyAndPublication : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "BoardChannelId",
            table: "crab_settings",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "ClosedThrough",
            table: "crab_settings",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CommissionedAtUtc",
            table: "crab_settings",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "GameplayChannelId",
            table: "crab_settings",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Publication",
            table: "crab_settings",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "BestAchievedAtUtc",
            table: "crab_players",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "BestCp",
            table: "crab_players",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "BestPositionSum",
            table: "crab_players",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "LastInteractionId",
            table: "crab_players",
            type: "bigint",
            nullable: true);

        migrationBuilder.AlterColumn<long>(
            name: "MessageId",
            table: "automod_bans",
            type: "bigint",
            nullable: true,
            oldClrType: typeof(long),
            oldType: "bigint");

        migrationBuilder.AddColumn<long>(
            name: "InteractionId",
            table: "automod_bans",
            type: "bigint",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "crab_editions",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                Day = table.Column<DateOnly>(type: "date", nullable: false),
                Proceedings = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_crab_editions", x => new { x.GuildId, x.Day });
            });

        migrationBuilder.CreateTable(
            name: "crab_promotions",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                InteractionId = table.Column<long>(type: "bigint", nullable: false),
                ServiceNumber = table.Column<int>(type: "integer", nullable: false),
                OccurredAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                FromGrade = table.Column<int>(type: "integer", nullable: false),
                ToGrade = table.Column<int>(type: "integer", nullable: false),
                NameRevision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_crab_promotions", x => new { x.GuildId, x.InteractionId, x.ServiceNumber });
            });

        migrationBuilder.CreateTable(
            name: "crabs",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                ServiceNumber = table.Column<int>(type: "integer", nullable: false),
                TiePosition = table.Column<int>(type: "integer", nullable: false),
                CareerHigh = table.Column<int>(type: "integer", nullable: false),
                Expeditions = table.Column<long>(type: "bigint", nullable: false),
                Inspections = table.Column<long>(type: "bigint", nullable: false),
                Commands = table.Column<long>(type: "bigint", nullable: false),
                GrandFleetCommands = table.Column<long>(type: "bigint", nullable: false),
                GrandArmadaCommands = table.Column<long>(type: "bigint", nullable: false),
                LargestForce = table.Column<int>(type: "integer", nullable: false),
                NameRevision = table.Column<long>(type: "bigint", nullable: false),
                Name = table.Column<string>(type: "text", nullable: true),
                NamedBy = table.Column<long>(type: "bigint", nullable: true),
                NamedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                FirstSeenUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_crabs", x => new { x.GuildId, x.ServiceNumber });
                table.CheckConstraint("CK_crabs_name", "num_nonnulls(\"Name\", \"NamedBy\", \"NamedAtUtc\") IN (0, 3)");
            });

        migrationBuilder.CreateTable(
            name: "crab_tenures",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                Sequence = table.Column<long>(type: "bigint", nullable: false),
                Holder = table.Column<int>(type: "integer", nullable: false),
                StartedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                EndedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                InteractionId = table.Column<long>(type: "bigint", nullable: true),
                IncomingRevision = table.Column<long>(type: "bigint", nullable: true),
                OutgoingRevision = table.Column<long>(type: "bigint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_crab_tenures", x => new { x.GuildId, x.Sequence });
                table.ForeignKey(
                    name: "FK_crab_tenures_crabs_GuildId_Holder",
                    columns: x => new { x.GuildId, x.Holder },
                    principalTable: "crabs",
                    principalColumns: new[] { "GuildId", "ServiceNumber" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_crab_promotions_GuildId_OccurredAtUtc",
            table: "crab_promotions",
            columns: new[] { "GuildId", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_crab_tenures_GuildId",
            table: "crab_tenures",
            column: "GuildId",
            unique: true,
            filter: "\"EndedAtUtc\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_crab_tenures_GuildId_Holder",
            table: "crab_tenures",
            columns: new[] { "GuildId", "Holder" });

        migrationBuilder.CreateIndex(
            name: "IX_crab_tenures_GuildId_StartedAtUtc",
            table: "crab_tenures",
            columns: new[] { "GuildId", "StartedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_crabs_GuildId_NamedBy",
            table: "crabs",
            columns: new[] { "GuildId", "NamedBy" });

        migrationBuilder.CreateIndex(
            name: "IX_crabs_GuildId_TiePosition",
            table: "crabs",
            columns: new[] { "GuildId", "TiePosition" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Refuse a downgrade if interaction-only bans have no message ID to restore.
        migrationBuilder.AlterColumn<long>(
            name: "MessageId",
            table: "automod_bans",
            type: "bigint",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "bigint",
            oldNullable: true);

        migrationBuilder.DropTable(
            name: "crab_editions");

        migrationBuilder.DropTable(
            name: "crab_promotions");

        migrationBuilder.DropTable(
            name: "crab_tenures");

        migrationBuilder.DropTable(
            name: "crabs");

        migrationBuilder.DropColumn(
            name: "BoardChannelId",
            table: "crab_settings");

        migrationBuilder.DropColumn(
            name: "ClosedThrough",
            table: "crab_settings");

        migrationBuilder.DropColumn(
            name: "CommissionedAtUtc",
            table: "crab_settings");

        migrationBuilder.DropColumn(
            name: "GameplayChannelId",
            table: "crab_settings");

        migrationBuilder.DropColumn(
            name: "Publication",
            table: "crab_settings");

        migrationBuilder.DropColumn(
            name: "BestAchievedAtUtc",
            table: "crab_players");

        migrationBuilder.DropColumn(
            name: "BestCp",
            table: "crab_players");

        migrationBuilder.DropColumn(
            name: "BestPositionSum",
            table: "crab_players");

        migrationBuilder.DropColumn(
            name: "LastInteractionId",
            table: "crab_players");

        migrationBuilder.DropColumn(
            name: "InteractionId",
            table: "automod_bans");
    }
}
