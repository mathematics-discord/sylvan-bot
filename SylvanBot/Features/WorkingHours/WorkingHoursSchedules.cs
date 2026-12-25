using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.WorkingHours;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.WorkingHours;

public sealed class WorkingHoursSchedules(
    IDbContextFactory<BotDbContext> contexts,
    TimeProvider time
)
{
    public async Task<string> SetPingRoleAsync(SocketGuild guild, IGuildUser caller, bool add, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        WorkingHoursSettings? settings = await db.WorkingHoursSettings.FindAsync([guild.Id], ct);

        if (settings?.PingRoleId is not { } id || guild.GetRole(id) is not { } role)
            return "Ask an administrator to configure the Working Hours ping role.";

        if (WorkingHoursGuildRules.GrantsModeration(role))
            return "Ask an administrator to configure a ping role without Timeout Members or Administrator.";

        IGuildUser member = guild.GetUser(caller.Id) ?? caller;
        bool hasRole = member.RoleIds.Contains(id);
        bool eligible = member.GuildPermissions.ModerateMembers;
        bool checkSchedule = hasRole != add && settings.Enabled && eligible;

        WorkingHoursPreference? preference = checkSchedule
            ? await db.WorkingHours
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.GuildId == guild.Id && item.MemberId == member.Id && item.Enabled, ct)
            : null;

        (bool apply, string message) = WorkingHoursPresentation.ManualRoleChange(
            role.Mention,
            add,
            hasRole,
            eligible,
            preference?.Window,
            time.GetUtcNow());

        if (!apply)
            return message;

        RequestOptions options = new RequestOptions { CancelToken = ct };

        if (add)
            await member.AddRoleAsync(id, options);
        else
            await member.RemoveRoleAsync(id, options);

        return message;
    }

    public async Task<string> SetScheduleAsync(
        ulong guildId,
        ulong memberId,
        string username,
        bool enable,
        string? start,
        string? end,
        string? timezone,
        CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        WorkingHoursSettings? settings = await db.WorkingHoursSettings.FindAsync([guildId], ct);

        if (settings is not { Enabled: true })
            throw new BotCommandException("Working Hours scheduling is disabled for this guild. No preference or role was changed.");

        DotNext.Optional<WorkingHoursWindow> window = ValidateSubmission(username, enable, start, end, timezone);

        await SaveScheduleAsync(db, guildId, memberId, window, ct);

        string response = window is { HasValue: true, Value: var accepted }
            ? string.Join("\n\n", WorkingHoursResponses.Accepted(accepted))
            : "Your schedule is disabled. Use `/mod on` or `/mod off` to manage your ping role.";

        return "Saved. " + response;
    }

    private static DotNext.Optional<WorkingHoursWindow> ValidateSubmission(
        string username,
        bool enable,
        string? start,
        string? end,
        string? timezone)
    {
        DotNext.Optional<WorkingHoursWindow> window = default;

        if (enable)
        {
            if (start is null || end is null)
                throw new BotCommandException("Enabling requires both start and end on every submission.");

            WorkingHoursWindow parsed = WorkingHoursTimeParser.Parse(start, end, timezone);

            window = new DotNext.Optional<WorkingHoursWindow>(parsed);
            string? rejection = WorkingHoursResponses.Rejection(parsed, username);

            if (rejection is not null)
                throw new BotCommandException(rejection);
        }
        else if (start is not null || end is not null || timezone is not null)
            throw new BotCommandException("Disabling accepts no start, end or timezone options.");

        return window;
    }

    private static async Task SaveScheduleAsync(
        BotDbContext db,
        ulong guildId,
        ulong memberId,
        DotNext.Optional<WorkingHoursWindow> window,
        CancellationToken ct)
    {
        WorkingHoursPreference? preference = await db.WorkingHours
            .SingleOrDefaultAsync(
                item => item.GuildId == guildId && item.MemberId == memberId,
                ct);

        if (window is { HasValue: true, Value: var schedule })
        {
            if (preference is null)
            {
                preference = new WorkingHoursPreference(guildId, memberId);
                db.WorkingHours.Add(preference);
            }

            preference.EnableSchedule(schedule);
        }
        else
            preference?.DisableSchedule();

        await db.SaveChangesAsync(ct);
    }
}