using SylvanBot.Application.Features.Crabs;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Crabs;

/// <summary>Records a private subscription choice. Only the publisher changes Discord roles.</summary>
/// <param name="game">Records the member’s choice for this guild.</param>
/// <param name="lifetime">Cancels database work during shutdown.</param>
/// <param name="logger">Reports unconfirmed choices without member details.</param>
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed class GazetteModule(CrabGame game, IHostApplicationLifetime lifetime, ILogger logger) : SlashCommandBase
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
        string result = "I could not confirm your choice. Please try again.";

        try
        {
            bool validClick = click.User is SocketGuildUser member
                && member.Guild.Id == Context.Guild.Id
                && click.Message.Author.Id == Context.Client.CurrentUser.Id;

            if (validClick && await game.SubscribeAsync(Context.Guild.Id, click.User.Id, subscribe, lifetime.ApplicationStopping))
                result = subscribe
                    ? "Your subscription request is saved. The Admiralty will confirm your 🦀 role with Discord."
                    : "Your request to unsubscribe is saved. The Admiralty will confirm removal of 🦀 with Discord.";
        }
        catch (Exception ex)
        {
            logger.Warning("Gazette choice unconfirmed for guild {GuildId} ({FailureType})", Context.Guild.Id, ex.GetType().Name);
        }

        await FollowupAsync(result, ephemeral: true, allowedMentions: AllowedMentions.None);
    }
}