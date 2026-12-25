using System.Diagnostics.CodeAnalysis;
using SylvanBot.Application.Features.WorkingHours;

namespace SylvanBot.Features.WorkingHours;

public sealed class WorkingHoursGuildRules(DiscordSocketClient client)
{
    public static bool GrantsModeration(IRole role) => role.Permissions.ModerateMembers || role.Permissions.Administrator;

    public ICollection<string> ConfigurationProblems(WorkingHoursSettings settings, SocketGuild? guild)
    {
        List<string> problems = [];

        if (settings.PingRoleId is not { } targetId)
            return ["Set a ping role before enabling."];

        SocketRole? target = guild?.GetRole(targetId);
        SocketGuildUser? bot = guild?.CurrentUser;

        bool manageable =
            target is not null
            && target.Id != settings.GuildId
            && !target.IsManaged
            && bot?.GuildPermissions.ManageRoles == true
            && bot.Hierarchy > target.Position;

        if (target is not null && GrantsModeration(target))
            problems.Add("The ping role must not grant Timeout Members or Administrator.");

        if (!manageable)
            problems.Add("The ping role is missing, @everyone, integration-managed or beyond the bot's Manage Roles permission/hierarchy.");

        return problems;
    }

    public bool IsReady([NotNullWhen(true)] SocketGuild? guild) =>
        client.ConnectionState == ConnectionState.Connected && guild is { IsConnected: true, HasAllMembers: true };
}