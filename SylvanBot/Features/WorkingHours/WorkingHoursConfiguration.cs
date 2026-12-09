using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.WorkingHours;
using SylvanBot.Application.Infrastructure.Data;

// ReSharper disable ClassNeverInstantiated.Global

namespace SylvanBot.Features.WorkingHours;

using DotNext;

public sealed class WorkingHoursConfiguration(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contexts,
    WorkingHoursGuildRules rules
)
{
    public async Task<string> UpdateAsync(ulong guildId, WorkingConditionsChange change, Optional<ulong> roleId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        WorkingHoursSettings? settings = await db.WorkingHoursSettings.FindAsync([guildId], ct);

        var isNew = settings is null;
        settings ??= new WorkingHoursSettings { GuildId = guildId };

        ApplyConfigurationChange(settings: settings, change: change, roleId: roleId);

        if (isNew)
            db.WorkingHoursSettings.Add(settings);

        await db.SaveChangesAsync(ct);

        return change switch
        {
            WorkingConditionsChange.Disable => "Scheduling disabled. Personal schedules have been retained.",
            WorkingConditionsChange.Enable => "Scheduling enabled. Sylvan will apply saved schedules on its next pass.",
            WorkingConditionsChange.PingRole =>
                "Ping role saved. Existing assignments of the old role are unchanged; no mass role migration is performed.",
            _ => "Working conditions saved.",
        };
    }

    private void ApplyConfigurationChange(WorkingHoursSettings settings, WorkingConditionsChange change, Optional<ulong> roleId)
    {
        SocketGuild? guild = client.GetGuild(settings.GuildId);

        if (roleId is { HasValue: true, Value: var submittedId })
        {
            SocketRole? role = guild?.GetRole(submittedId);

            var available = client.ConnectionState == ConnectionState.Connected && guild is { IsConnected: true };

            if (!available || role is null)
                throw new BotCommandException("The selected role is unavailable in this guild. No settings changed.");

            if (WorkingHoursGuildRules.GrantsModeration(role))
                throw new BotCommandException("The ping role must not grant Timeout Members or Administrator.");

            if (role.IsManaged)
                throw new BotCommandException("An integration-managed role cannot be the ping role.");
        }

        switch (change)
        {
            case WorkingConditionsChange.Enable:
            {
                ICollection<string> problems = rules.ConfigurationProblems(settings: settings, guild: guild);

                if (problems.Count > 0)
                    throw new BotCommandException(string.Join(separator: '\n', values: problems));

                settings.Enabled = true;

                break;
            }
            case WorkingConditionsChange.Disable:
                settings.Enabled = false;

                break;
            case WorkingConditionsChange.PingRole when roleId.HasValue:
                settings.SetPingRole(roleId.Value);
                break;
            default:
                throw new BotCommandException("Choose a role for this configuration change.");
        }
    }
}