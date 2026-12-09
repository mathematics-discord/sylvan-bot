using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.WorkingHours;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.WorkingHours;

public sealed class WorkingHoursConfigurationView(DiscordSocketClient client, IDbContextFactory<BotDbContext> contexts, WorkingHoursGuildRules rules)
{
    public async Task<string> ShowAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        WorkingHoursSettings? settings = await db.WorkingHoursSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.GuildId == guildId, cancellationToken: ct);

        settings ??= new WorkingHoursSettings { GuildId = guildId };

        SocketGuild guild = client.GetGuild(guildId);
        ICollection<string> problems = rules.IsReady(guild)
            ? rules.ConfigurationProblems(settings: settings, guild: guild)
            : ["Member data is not ready; role reconciliation is pending."];

        var target = settings.PingRoleId is { } id ? $"<@&{id}>" : "unset";

        return $"Working Hours: {(settings.Enabled ? "enabled" : "disabled")}\n"
               + $"Ping role: {target}\n"
               + (problems.Count == 0
                   ? "Configuration is valid."
                   : string.Join(separator: '\n', values: problems));
    }
}