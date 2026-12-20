using System.Diagnostics.CodeAnalysis;

namespace SylvanBot.Features.WorkingHours;

using DotNext;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.WorkingHours;
using SylvanBot.Application.Infrastructure.Data;

[SuppressMessage("ReSharper", "ClassNeverInstantiated.Global")]
public sealed class WorkingHoursReconciler(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contexts,
    WorkingHoursGuildRules rules,
    TimeProvider time,
    ILogger logger
)
{
    public async Task ReconcileAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        WorkingHoursSettings? settings = await db.WorkingHoursSettings.FindAsync([guildId], ct);

        if (settings is null)
            return;

        SocketGuild guild = client.GetGuild(guildId);

        if (!rules.IsReady(guild))
            return;

        // Ready guild role metadata confirms deletions. Never infer deletion while disconnected.
        if (settings.PingRoleId is { } target && guild.GetRole(target) is null)
            settings.PingRoleId = null;

        if (settings.PingRoleId is null)
            settings.Enabled = false;

        await db.SaveChangesAsync(ct);

        ICollection<string> problems = rules.ConfigurationProblems(settings, guild);

        if (problems.Count > 0)
        {
            logger.Warning("Working Hours blocked in guild {GuildId}: {Problems}", guildId, string.Join("; ", problems));
            return;
        }

        Dictionary<ulong, WorkingHoursPreference> preferences = await db.WorkingHours
            .Where(item => item.GuildId == guildId && item.Enabled)
            .ToDictionaryAsync(item => item.MemberId, ct);

        SocketRole pingRole = guild.GetRole(settings.PingRoleId!.Value);

        IEnumerable<ulong> holders = pingRole.Members
            .Select(member => member.Id);

        IEnumerable<ulong> members = preferences.Keys
            .Union(holders);

        foreach (var memberId in members)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                preferences.TryGetValue(memberId, out WorkingHoursPreference? preference);

                await ReconcileMemberAsync(db, settings, guild, pingRole.Id, memberId, preference, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "Working Hours update pending for guild {GuildId}, member {MemberId}", settings.GuildId, memberId);
            }
        }
    }

    private async Task ReconcileMemberAsync(
        BotDbContext db,
        WorkingHoursSettings settings,
        SocketGuild guild,
        ulong target,
        ulong memberId,
        WorkingHoursPreference? preference,
        CancellationToken ct)
    {
        IGuildUser? member = guild.GetUser(memberId);
        var eligible = member?.GuildPermissions.ModerateMembers == true;

        if (!eligible && preference is { Enabled: true })
        {
            preference.DisableSchedule();
            await db.SaveChangesAsync(ct);
        }

        if (member is null)
            return;

        var active = settings.Enabled && preference is { Enabled: true, Window: { } window } && window.IsActive(time.GetUtcNow());

        Optional<bool> desired = settings.DesiredPingRole(eligible, preference?.Enabled == true, active);

        if (!desired.HasValue || member.RoleIds.Contains(target) == desired.Value)
            return;

        RequestOptions request = new RequestOptions { CancelToken = ct, AuditLogReason = "Working Hours: reconcile configured ping role" };

        if (desired.Value)
            await member.AddRoleAsync(target, request);
        else
            await member.RemoveRoleAsync(target, request);
    }
}