using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SylvanBot.Application.Features.WorkingHours.Persistence;

public sealed class WorkingHoursSettingsConfiguration
    : IEntityTypeConfiguration<WorkingHoursSettings>
{
    public void Configure(EntityTypeBuilder<WorkingHoursSettings> builder)
    {
        builder.ToTable(
            "working_hours_settings",
            table =>
            {
                table.HasCheckConstraint("CK_working_hours_settings_identity", "\"GuildId\" <> 0");

                table.HasCheckConstraint(
                    "CK_working_hours_settings_target",
                    "\"PingRoleId\" IS NULL OR (\"PingRoleId\" <> 0 AND \"PingRoleId\" <> \"GuildId\")");

                table.HasCheckConstraint("CK_working_hours_settings_enabled", "NOT \"Enabled\" OR \"PingRoleId\" IS NOT NULL");
            });

        builder.HasKey(settings => settings.GuildId);
        builder.Property(settings => settings.GuildId).ValueGeneratedNever();
        builder.Property(settings => settings.Enabled).HasDefaultValue(false);
    }
}
