using SylvanBot.Gateway;

namespace SylvanBot.Features.Tickets;

public sealed class TicketReactionGatewayHandler(
    DiscordSocketClient client,
    IServiceScopeFactory scopes,
    TicketDeliveryWorker worker,
    IHostApplicationLifetime lifetime,
    ILogger logger)
    : IDiscordGatewayHandler
{
    public Task InitializeAsync(CancellationToken ct)
    {
        client.ReactionAdded += AddedAsync;
        return Task.CompletedTask;
    }

    public void Unsubscribe()
    {
        client.ReactionAdded -= AddedAsync;
    }

    internal static bool IsApprovalEmoji(string name, bool custom)
    {
        if (custom)
            return string.Equals(name, "ratified", StringComparison.Ordinal);

        return name.Replace("\uFE0F", string.Empty, StringComparison.Ordinal) is "✅" or "👍";
    }

    private async Task AddedAsync(Cacheable<IUserMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel, SocketReaction reaction)
    {
        bool bot = reaction.UserId == client.CurrentUser.Id || (reaction.User.IsSpecified && reaction.User.Value.IsBot);

        if (bot || reaction.Channel is not IGuildChannel guildChannel || !IsApprovalEmoji(reaction.Emote.Name, reaction.Emote is Emote))
            return;

        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            TicketCoordinator coordinator = scope.ServiceProvider.GetRequiredService<TicketCoordinator>();

            if (await coordinator.ApproveReactionAsync(guildChannel.GuildId, channel.Id, message.Id, reaction.UserId, lifetime.ApplicationStopping))
                worker.Wake(guildChannel.GuildId);
        }
        catch (BotCommandException exception)
        {
            logger.Information(
                "Ticket reaction refused on message {MessageId} for {UserId}: {Reason}",
                message.Id,
                reaction.UserId,
                exception.Message);
        }
        catch (Exception exception) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            logger.Warning(exception, "Ticket reaction failed on message {MessageId} for {UserId}", message.Id, reaction.UserId);
        }
    }
}