using Discord.Rest;
using SylvanBot.Features.Automod;

namespace SylvanBot.Features.Crabs;

internal static class CrabStaffNotice
{
    internal enum Viewer
    {
        /// <summary>Access granted to an unknown principal or a member outside the verified staff roles.</summary>
        Unverified,

        /// <summary>Explicit user grant for Sylvan itself.</summary>
        Bot,

        /// <summary>Role with a recognised staff permission.</summary>
        Staff,
    }

    internal static bool Required(AutomodOutcome outcome) =>
        outcome is AutomodOutcome.Failed or AutomodOutcome.Skipped or AutomodOutcome.Uncertain;

    internal static bool Private(RestGuild guild, ITextChannel channel, ulong guildId, ulong botId)
    {
        if (channel.GuildId != guildId || guild.Id != guildId || guild.GetRole(guildId)?.Permissions.Administrator != false)
            return false;

        // A deny on everyone applies after base role permissions. Any explicit allow can reopen the channel.
        IReadOnlyCollection<Overwrite> overwrites = channel.PermissionOverwrites;

        bool denied = overwrites
            .Any(o => o.TargetType == PermissionTarget.Role && o.TargetId == guildId && o.Permissions.ViewChannel == PermValue.Deny);

        IEnumerable<Viewer> grants = overwrites
            .Where(o => o.Permissions.ViewChannel == PermValue.Allow)
            .Select(o => Classify(o, guild, botId));

        return StaffOnly(denied, grants);
    }

    internal static bool StaffOnly(bool everyoneDenied, IEnumerable<Viewer> grants)
    {
        if (!everyoneDenied)
            return false;

        bool staff = false;

        foreach (Viewer viewer in grants)
        {
            if (viewer == Viewer.Unverified)
                return false;

            staff |= viewer == Viewer.Staff;
        }

        return staff;
    }

    private static Viewer Classify(Overwrite grant, RestGuild guild, ulong botId)
    {
        if (grant.TargetType == PermissionTarget.User)
            return grant.TargetId == botId ? Viewer.Bot : Viewer.Unverified;

        GuildPermissions? permissions = guild.GetRole(grant.TargetId)?.Permissions;
        bool staff = permissions is { Administrator: true } or { ModerateMembers: true } or { BanMembers: true } or { ViewAuditLog: true };
        return staff ? Viewer.Staff : Viewer.Unverified;
    }
}