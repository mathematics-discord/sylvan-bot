namespace SylvanBot.Application.Features.WorkingHours;

public sealed class WorkingHoursSettings
{
    public ulong GuildId { get; set; }

    public bool Enabled { get; set; }

    public ulong? PingRoleId { get; set; }

    public void SetPingRole(ulong roleId)
    {
        if (Enabled)
            throw new BotCommandException("Disable Working Hours before changing the ping role.");

        if (roleId == 0 || roleId == GuildId)
            throw new BotCommandException("The ping role must be a valid role other than @everyone.");

        PingRoleId = roleId;
    }

    public Optional<bool> DesiredPingRole(bool eligible, bool scheduleEnabled, bool active)
    {
        if (!eligible)
            return new Optional<bool>(value: false);

        return Enabled && scheduleEnabled ? new Optional<bool>(active) : default;
    }
}
