using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Interactions;

namespace SylvanBot.Features.SylvanMail;

[Group("modmail", "Manage a ModMail conversation")]
[CommandContextType(InteractionContextType.Guild)]
public sealed class ModMailModule(
    SylvanMailLifecycle lifecycle,
    SylvanMailLocks locks,
    ISylvanMailForum forum,
    IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("resolve", "Resolve this conversation and schedule it to close")]
    public async Task ResolveAsync()
    {
        using IDisposable conversationLock = await AcquireConversationLockAsync();
        (DateTimeOffset deadline, PostUpdateOutcome outcome) = await lifecycle.ResolveAsync(Context.Channel.Id, lifetime.ApplicationStopping);
        var timestamp = $"<t:{deadline.ToUnixTimeSeconds()}:R>";

        if (outcome == PostUpdateOutcome.AlreadyDue)
        {
            await RespondPrivatelyAsync($"This post was already scheduled to close {timestamp}.");
            return;
        }

        await AnnounceAsync(outcome, $"Resolved by <@{Context.User.Id}>. This post closes {timestamp}.");
    }

    [SlashCommand("unresolve", "Reopen this conversation and cancel any scheduled closure")]
    public async Task UnresolveAsync()
    {
        using IDisposable conversationLock = await AcquireConversationLockAsync();
        PostUpdateOutcome outcome = await lifecycle.UnresolveAsync(Context.Channel.Id, lifetime.ApplicationStopping);
        await AnnounceAsync(outcome, $"Marked unresolved by <@{Context.User.Id}>. This post will stay open.");
    }

    private async Task<IDisposable> AcquireConversationLockAsync()
    {
        if (Context.Channel is not SocketThreadChannel thread
            || Context.User is not SocketGuildUser moderator
            || moderator.GetPermissions(thread.ParentChannel) is not { ViewChannel: true, SendMessagesInThreads: true })
            throw new BotCommandException("Use this command in a ModMail post where you can send replies.");

        await DeferAsync(ephemeral: true);
        DotNext.Optional<ulong> userId = await lifecycle.ConversationUserAsync(thread.Id, lifetime.ApplicationStopping);
        if (!userId.HasValue)
            throw new BotCommandException("Use this command in a mapped post in the current ModMail forum.");

        return await locks.ConversationAsync(userId.Value, lifetime.ApplicationStopping);
    }

    private async Task AnnounceAsync(PostUpdateOutcome outcome, string notice)
    {
        if (outcome == PostUpdateOutcome.Missing)
            throw new BotCommandException($"{notice} The status was saved, but the mapped post is missing.");

        if (outcome == PostUpdateOutcome.Unconfirmed)
            throw new BotCommandException($"{notice} The status was saved, but the post update could not be confirmed.");

        try
        {
            await forum.SendStatusNoticeAsync(Context.Channel.Id, notice, lifetime.ApplicationStopping);
        }
        catch (Exception exception) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            throw new BotCommandException($"{notice} The status was saved, but the notice could not be confirmed.", exception);
        }

        if (outcome == PostUpdateOutcome.TagPending)
            notice += " Sylvan could not apply the tag and will retry.";

        await RespondPrivatelyAsync(notice);
    }

    private Task RespondPrivatelyAsync(string text) =>
        ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = text;
            properties.AllowedMentions = AllowedMentions.None;
        });
}