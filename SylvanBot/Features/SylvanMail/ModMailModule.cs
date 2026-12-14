using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Interactions;
using static SylvanBot.Application.Features.SylvanMail.PostUpdateOutcome;

namespace SylvanBot.Features.SylvanMail;

[Group("modmail", "Manage a ModMail conversation")]
[CommandContextType(InteractionContextType.Guild)]
public sealed class ModMailModule(
    SylvanMailLifecycle lifecycle,
    SylvanMailLocks locks,
    IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("resolve", "Resolve this conversation and schedule it to close")]
    public Task ResolveAsync() => UpdateStatusAsync(resolve: true);

    [SlashCommand("unresolve", "Reopen this conversation and cancel any scheduled closure")]
    public Task UnresolveAsync() => UpdateStatusAsync(resolve: false);

    private static string FormatReply(PostUpdateOutcome outcome, ulong moderatorId) =>
        outcome switch
        {
            AlreadyDue due => $"This post was already scheduled to close <t:{due.Deadline.ToUnixTimeSeconds()}:R>.",
            Updated updated => FormatNotice(moderatorId, updated.Deadline),
            Missing missing => $"{FormatNotice(moderatorId, missing.Deadline)} The status was saved, but the mapped post is missing.",
            Unconfirmed unconfirmed => $"{FormatNotice(moderatorId, unconfirmed.Deadline)
            } The status was saved, but the post update could not be confirmed.",
            TagPending pending => $"{FormatNotice(moderatorId, pending.Deadline)} Sylvan could not apply the tag and will retry.",
        };

    private static string FormatNotice(ulong moderatorId, DotNext.Optional<DateTimeOffset> deadline) =>
        deadline is { HasValue: true, Value: var closesAt }
            ? $"Resolved by <@{moderatorId}>. This post closes <t:{closesAt.ToUnixTimeSeconds()}:R>."
            : $"Marked unresolved by <@{moderatorId}>.";

    private async Task UpdateStatusAsync(bool resolve)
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
            PostUpdateOutcome outcome = resolve
                ? await lifecycle.ResolveAsync(thread.Id, ct)
                : await lifecycle.UnresolveAsync(thread.Id, ct);

            reply = FormatReply(outcome, moderator.Id);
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