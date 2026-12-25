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
            .SingleOrDefaultAsync(item => item.GuildId == guildId, ct);

        settings ??= new WorkingHoursSettings { GuildId = guildId };

        SocketGuild guild = client.GetGuild(guildId);

        ICollection<string> problems = rules.IsReady(guild)
            ? rules.ConfigurationProblems(settings, guild)
            : ["Member data is not ready; role reconciliation is pending."];

        string target = settings.PingRoleId is { } id ? $"<@&{id}>" : "unset";

        return $"Working Hours: {(settings.Enabled ? "enabled" : "disabled")}\n"
            + $"Ping role: {target}\n"
            + (problems.Count == 0
                ? "Configuration is valid."
                : string.Join(separator: '\n', problems));
    }
}