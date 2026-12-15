using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SylvanBot.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261209215055_RemoveWorkingHoursEligibleRoles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "working_hours_eligible_roles");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "working_hours_eligible_roles",
            columns: table => new
            {
                GuildId = table.Column<long>(type: "bigint", nullable: false),
                RoleId = table.Column<long>(type: "bigint", nullable: false),
                IsExempt = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_working_hours_eligible_roles", x => new { x.GuildId, x.RoleId });
                table.CheckConstraint("CK_working_hours_eligible_roles_identity", "\"RoleId\" <> 0 AND \"RoleId\" <> \"GuildId\"");
                table.ForeignKey(
                    name: "FK_working_hours_eligible_roles_working_hours_settings_GuildId",
                    column: x => x.GuildId,
                    principalTable: "working_hours_settings",
                    principalColumn: "GuildId",
                    onDelete: ReferentialAction.Cascade);
            });
    }
}
