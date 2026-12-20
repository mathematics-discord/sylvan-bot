using Discord.Rest;
using SylvanBot.Features.Automod;

namespace SylvanBot.Features.Crabs;

internal static class CrabStaffNotice
{
    internal static bool Required(AutomodOutcome outcome) =>
        outcome is AutomodOutcome.Failed or AutomodOutcome.Skipped or AutomodOutcome.Uncertain;

    internal static bool Private(RestGuild guild, ITextChannel channel, ulong guildId, ulong botId)
    {
        if (channel.GuildId != guildId || guild.Id != guildId || guild.GetRole(guildId)?.Permissions.Administrator != false)
            return false;

        // A deny on everyone applies after base role permissions. Any explicit allow can reopen the channel.
        var overwrites = channel.PermissionOverwrites;
        var denied = overwrites
            .Any(o => o.TargetType == PermissionTarget.Role && o.TargetId == guildId && o.Permissions.ViewChannel == PermValue.Deny);
        var grants = overwrites
            .Where(o => o.Permissions.ViewChannel == PermValue.Allow)
            .Select(o => o.TargetType == PermissionTarget.User
                ? o.TargetId == botId ? Viewer.Bot : Viewer.Unverified
                : Classify(guild.GetRole(o.TargetId)));
        return StaffOnly(denied, grants);
    }

    private static Viewer Classify(IRole? role) =>
        role?.Permissions is { Administrator: true } or { ModerateMembers: true } or { BanMembers: true } or { ViewAuditLog: true }
            ? Viewer.Staff
            : Viewer.Unverified;

    internal enum Viewer { Unverified, Bot, Staff }

    internal static bool StaffOnly(bool everyoneDenied, IEnumerable<Viewer> grants)
    {
        if (!everyoneDenied)
            return false;

        var staff = false;
        foreach (Viewer viewer in grants)
        {
            if (viewer == Viewer.Unverified)
                return false;

            staff |= viewer == Viewer.Staff;
        }

        return staff;
    }
}
