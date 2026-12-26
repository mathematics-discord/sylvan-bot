using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Interactions;
using static SylvanBot.Features.SylvanMail.PostUpdate;

namespace SylvanBot.Features.SylvanMail;

[Group("modmail", "Manage a ModMail conversation")]
[CommandContextType(InteractionContextType.Guild)]
public sealed class ModMailModule(
    MailCases cases,
    MailForum forum,
    MailSilences silences,
    MailDelivery delivery,
    MailRuntime runtime,
    IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("resolve", "Resolve and archive this conversation now")]
    public Task ResolveAsync() => UpdateStatusAsync(resolve: true);

    [SlashCommand("unresolve", "Reopen this conversation without pinging staff")]
    public Task UnresolveAsync() => UpdateStatusAsync(resolve: false);

    [SlashCommand("silence", "Temporarily stop incoming messages from this user")]
    public Task SilenceAsync(
        [Summary(description: "How long to silence the user, for example 30m or 1 day 8 hours")]
        string duration,
        [Summary(description: "Reason to send to the user")] [MaxLength(MailSilences.ReasonLimit)]
        string? reason = null) =>
        RunInPostAsync(async (threadId, moderatorId, ct) =>
        {
            (SylvanMailSilence silence, _) = await silences.ChangeAsync(threadId, duration, ct);
            string dm = MailSilences.SilenceMessage(silence.ExpiresAt, reason);
            string notice = SilenceNotice(moderatorId, silence.UserId, silence.ExpiresAt);
            await SetReplyAsync(WithDeliveryWarning(notice, await delivery.NotifyAsync(silence.UserId, dm)));
        });

    [SlashCommand("unsilence", "Restore this user's ability to send messages to ModMail")]
    public Task UnsilenceAsync() =>
        RunInPostAsync(async (threadId, moderatorId, ct) =>
        {
            (SylvanMailSilence silence, DotNext.Optional<SylvanMailConversation> reopened) =
                await silences.ChangeAsync(threadId, default, ct);

            ulong userId = silence.UserId;
            string notice = RestorationNotice(moderatorId, userId);

            if (reopened.TryGet(out SylvanMailConversation? post) && await forum.SyncAsync(post, ct) != Updated)
                notice += " Sylvan could not confirm the post update.";

            await SetReplyAsync(WithDeliveryWarning(notice, await delivery.NotifyAsync(userId, MailSilences.RestoredMessage)));
        });

    internal static string SilenceNotice(ulong moderatorId, ulong userId, DateTimeOffset expiry) =>
        $"<@{moderatorId}> has temporarily prevented <@{userId}> from sending messages here. "
        + $"This expires <t:{expiry.ToUnixTimeSeconds()}:R>. To revert this, use `/modmail unsilence` in this thread.";

    internal static string RestorationNotice(ulong moderatorId, ulong userId) => $"<@{moderatorId}> has restored <@{userId}>'s ModMail access.";

    private static string WithDeliveryWarning(string notice, bool notified) =>
        notified ? notice : $"{notice} Sylvan could not confirm delivery of the DM to the user.";

    private Task UpdateStatusAsync(bool resolve) =>
        RunInPostAsync(async (threadId, moderatorId, ct) =>
        {
            SylvanMailConversation post = await cases.ResolveAsync(threadId, resolve, ct);
            string notice = resolve ? $"Resolved by <@{moderatorId}>." : $"Marked unresolved by <@{moderatorId}>.";

            // Finish the public response while the thread is writable. A failed response must not prevent archival.
            PostUpdate outcome;

            try
            {
                if (resolve)
                    await SetReplyAsync(notice);
            }
            finally
            {
                outcome = await forum.SyncAsync(post, ct);
            }

            if (resolve && outcome == Updated)
                return;

            string reply = outcome switch
            {
                Updated => notice,
                Missing => $"{notice} The status was saved, but the mapped post is missing.",
                Unconfirmed => $"{notice} The status was saved, but the post update could not be confirmed.",
                TagPending => $"{notice} Sylvan will retry applying the tag. Ask an administrator to check the forum tag names.",
                _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
            };

            if (resolve)
                await FollowupAsync(reply, ephemeral: true, allowedMentions: AllowedMentions.None);
            else
                await SetReplyAsync(reply);
        });

    private async Task RunInPostAsync(Func<ulong, ulong, CancellationToken, Task> action)
    {
        if (Context.Channel is not SocketThreadChannel thread
            || Context.User is not SocketGuildUser moderator
            || moderator.GetPermissions(thread.ParentChannel) is not { ViewChannel: true, SendMessagesInThreads: true })
            throw new BotCommandException("Use this command in a ModMail post where you can send replies.");

        await DeferAsync(ephemeral: false);
        CancellationToken ct = lifetime.ApplicationStopping;
        using MailboxLease mailbox = await runtime.EnterAsync(ct);

        try
        {
            await action(thread.Id, moderator.Id, ct);
        }
        catch (BotCommandException exception)
        {
            await SetReplyAsync(exception.Message);
        }
    }

    private Task SetReplyAsync(string reply) =>
        ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = reply;
            properties.AllowedMentions = AllowedMentions.None;
        });
}