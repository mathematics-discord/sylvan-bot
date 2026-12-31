using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sentry.Persistence.Migrations;

public partial class _20261231061324_InitialDuties : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Duties",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                GuildId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                UserId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                RoleId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                Capability = table.Column<string>(type: "text", nullable: false),
                Permissions = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                JoinedUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                SubjectHash = table.Column<string>(type: "text", nullable: false),
                Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Confirmed = table.Column<bool>(type: "boolean", nullable: false),
                Ending = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Duties", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Duties_GuildId_UserId_Capability",
            table: "Duties",
            columns: new[] { "GuildId", "UserId", "Capability" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Duties_GuildId_UserId_RoleId",
            table: "Duties",
            columns: new[] { "GuildId", "UserId", "RoleId" },
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Duties");
    }
}