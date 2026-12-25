using Discord.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Features.Activity;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Activity;

[Group("activity", "Manage your participation in activity XP.")]
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed class ActivityModule(ActivityService activity, IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("optout", "Stop earning activity XP, erase your progress, and remove your activity roles.")]
    public Task OptOutAsync() => SetParticipationAsync(optedOut: true);

    [SlashCommand("optin", "Resume earning activity XP from zero after opting out.")]
    public Task OptInAsync() => SetParticipationAsync(optedOut: false);

    private async Task SetParticipationAsync(bool optedOut)
    {
        await DeferAsync(ephemeral: true);
        CancellationToken ct = lifetime.ApplicationStopping;
        string response = optedOut ? "Activity tracking stopped and your progress erased." : "You are participating in activity XP.";

        await activity.RunAsync(
            Context.Guild.Id,
            async db =>
            {
                ActivityMember? member = await db.ActivityMembers.FindAsync([Context.Guild.Id, Context.User.Id], ct);

                if (!optedOut && member is not { OptedOut: true })
                    return;

                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);

                if (member is null)
                    await ActivityService.AddMemberAsync(db, Context.Guild.Id, Context.User.Id, xp: 0m, ct);

                DateTimeOffset now = DateTimeOffset.UtcNow;

                await db.ActivityMembers
                    .Where(row => row.GuildId == Context.Guild.Id && row.UserId == Context.User.Id)
                    .ExecuteUpdateAsync(
                        update => update
                            .SetProperty(row => row.Xp, valueExpression: 0m)
                            .SetProperty(row => row.OptedOut, optedOut)
                            .SetProperty(row => row.ResetAt, now),
                        ct);

                await db.ActivityAwards
                    .Where(row => row.GuildId == Context.Guild.Id && row.UserId == Context.User.Id)
                    .ExecuteDeleteAsync(ct);

                await transaction.CommitAsync(ct);

                try
                {
                    await activity.ReconcileScoreAsync(db, Context.Guild, Context.User.Id, ct);
                }
                catch (HttpException)
                {
                    response += " Discord refused activity-role removal. Your progress is still zero; run /activity optout to retry.";
                }
            },
            ct);

        await ModifyOriginalResponseAsync(properties => properties.Content = response);
    }
}