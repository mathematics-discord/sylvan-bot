using SylvanBot.Application.Features.Crabs;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Crabs;

/// <summary>Records a private subscription choice. Only the publisher changes Discord roles.</summary>
/// <param name="game">Serialises the choice with channel moves and issue changes.</param>
/// <param name="records">Reads publication receipts.</param>
/// <param name="lifetime">Cancels database work during shutdown.</param>
/// <param name="logger">Reports unconfirmed choices without member details.</param>
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed class GazetteModule(CrabGame game, CrabRecords records, IHostApplicationLifetime lifetime, ILogger logger) : SlashCommandBase
{
    internal const string SubscribeId = "cr3:gazette:subscribe";
    internal const string UnsubscribeId = "cr3:gazette:unsubscribe";

    /// <summary>Requests the current guild’s Gazette role, independently of any player record.</summary>
    [ComponentInteraction(SubscribeId)]
    public Task SubscribeAsync() => ChangeAsync(subscribe: true);

    /// <summary>Withdraws a subscription, including while the role is being rebuilt.</summary>
    [ComponentInteraction(UnsubscribeId)]
    public Task UnsubscribeAsync() => ChangeAsync(subscribe: false);

    private async Task ChangeAsync(bool subscribe)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        await click.DeferLoadingAsync(ephemeral: true);
        var result = "Use the buttons on the current Admiralty Gazette.";

        try
        {
            if (await RecordAsync(click, subscribe, lifetime.ApplicationStopping))
                result = subscribe
                    ? "Your subscription request is saved. The Admiralty will confirm your 🦀 role with Discord."
                    : "Your request to unsubscribe is saved. The Admiralty will confirm removal of 🦀 with Discord.";
        }
        catch (Exception ex)
        {
            logger.Warning("Gazette choice unconfirmed for guild {GuildId} ({FailureType})", Context.Guild.Id, ex.GetType().Name);
            result = "I could not confirm your choice. You can try again on the current issue.";
        }

        await FollowupAsync(result, ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    private async Task<bool> RecordAsync(SocketMessageComponent click, bool subscribe, CancellationToken ct)
    {
        if (click.User is not SocketGuildUser member || member.Guild.Id != Context.Guild.Id)
            return false;

        var guild = member.Guild.Id;
        DotNext.Optional<CrabSettings> saved = await records.SettingsAsync(guild, ct);

        if (!saved.TryGet(out CrabSettings? settings))
            return false;

        CrabPublication state = CrabPublication.Read(settings.Publication);
        CrabPublication.Post? post = state.SubscriptionPost;

        if (post is null || post.Id != click.Message.Id || click.Channel.Id != post.Identity.Channel)
            return false;

        if (!Verified(click.Message, guild, post.Identity))
            return false;

        return await game.SubscribeAsync(guild, post, member.Id, subscribe, ct);
    }

    private bool Verified(IMessage message, ulong guild, CrabPublication.Attempt issue) =>
        CrabBoardMessage.Owned(message, guild, issue.Channel, Context.Client.CurrentUser.Id)
        && CrabBoardMessage.Identifies(message, issue)
        && CrabBoardMessage.Matches(message, issue.Proof, issue.Issue);
}
