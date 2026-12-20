using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Interactions;
using static SylvanBot.Application.Features.SylvanMail.PostUpdateOutcome;

namespace SylvanBot.Features.SylvanMail;

[Group("modmail", "Manage a ModMail conversation")]
[CommandContextType(InteractionContextType.Guild)]
public sealed class ModMailModule(
    SylvanMailLifecycle lifecycle,
    SylvanMailSilences silences,
    SylvanMailLocks locks,
    IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("resolve", "Resolve this conversation and schedule it to close")]
    public Task ResolveAsync() => UpdateStatusAsync(resolve: true);

    [SlashCommand("unresolve", "Reopen this conversation and cancel any scheduled closure")]
    public Task UnresolveAsync() => UpdateStatusAsync(resolve: false);

    [SlashCommand("silence", "Temporarily stop incoming messages from this user")]
    public Task SilenceAsync(
        [Summary(description: "How long to silence the user, for example 30m or 1 day 8 hours")]
        string duration,
        [Summary(description: "Reason to send to the user")] [MaxLength(SylvanMailSilences.ReasonLimit)]
        string? reason = null) =>
        RunInPostAsync(async (threadId, moderatorId, ct) =>
        {
            DotNext.Optional<string> explanation = string.IsNullOrWhiteSpace(reason) ? default : new DotNext.Optional<string>(reason);
            (ulong UserId, DateTimeOffset ExpiresAt, bool Notified) result = await silences.SilenceAsync(threadId, duration, explanation, ct);
            var notice = SilenceNotice(moderatorId, result.UserId, result.ExpiresAt);
            return WithDeliveryWarning(notice, result.Notified);
        });

    [SlashCommand("unsilence", "Restore this user's ability to send messages to ModMail")]
    public Task UnsilenceAsync() =>
        RunInPostAsync(async (threadId, moderatorId, ct) =>
        {
            (ulong UserId, bool Notified, bool PostUpdated) result = await silences.UnsilenceAsync(threadId, ct);
            var notice = RestorationNotice(moderatorId, result.UserId);

            if (!result.PostUpdated)
                notice += " Sylvan could not confirm the post update.";

            return WithDeliveryWarning(notice, result.Notified);
        });

    internal static string SilenceNotice(ulong moderatorId, ulong userId, DateTimeOffset expiry) =>
        $"<@{moderatorId}> has temporarily prevented <@{userId}> from sending messages here. "
        + $"This expires <t:{expiry.ToUnixTimeSeconds()}:R>. To revert this, use `/modmail unsilence` in this thread.";

    internal static string RestorationNotice(ulong moderatorId, ulong userId) => $"<@{moderatorId}> has restored <@{userId}>'s ModMail access.";

    private static string WithDeliveryWarning(string notice, bool notified) =>
        notified ? notice : $"{notice} Sylvan could not confirm delivery of the DM to the user.";

    private static string FormatReply(PostUpdateOutcome outcome, ulong moderatorId)
    {
        DotNext.Optional<DateTimeOffset> deadline = outcome.Deadline;

        var notice = deadline is { HasValue: true, Value: var closesAt }
            ? $"Resolved by <@{moderatorId}>. This post closes <t:{closesAt.ToUnixTimeSeconds()}:R>."
            : $"Marked unresolved by <@{moderatorId}>.";

        return outcome switch
        {
            AlreadyDue => $"This post was already scheduled to close <t:{deadline.Value.ToUnixTimeSeconds()}:R>.",
            Updated => notice,
            Missing => $"{notice} The status was saved, but the mapped post is missing.",
            Unconfirmed => $"{notice} The status was saved, but the post update could not be confirmed.",
            TagPending => $"{notice} Sylvan could not apply the tag and will retry.",
        };
    }

    private Task UpdateStatusAsync(bool resolve) =>
        RunInPostAsync(async (threadId, moderatorId, ct) =>
        {
            PostUpdateOutcome outcome = resolve
                ? await lifecycle.ResolveAsync(threadId, ct)
                : await lifecycle.UnresolveAsync(threadId, ct);

            return FormatReply(outcome, moderatorId);
        });

    private async Task RunInPostAsync(Func<ulong, ulong, CancellationToken, Task<string>> action)
    {
        if (Context.Channel is not SocketThreadChannel thread
            || Context.User is not SocketGuildUser moderator
            || moderator.GetPermissions(thread.ParentChannel) is not { ViewChannel: true, SendMessagesInThreads: true })
            throw new BotCommandException("Use this command in a ModMail post where you can send replies.");

        await DeferAsync(ephemeral: false);
        CancellationToken ct = lifetime.ApplicationStopping;
        using IDisposable mailbox = await locks.MailboxAsync(ct);
        string reply;

        try
        {
            reply = await action(thread.Id, moderator.Id, ct);
        }
        catch (BotCommandException exception)
        {
            reply = exception.Message;
        }

        await ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = reply;
            properties.AllowedMentions = AllowedMentions.None;
        });
    }
}