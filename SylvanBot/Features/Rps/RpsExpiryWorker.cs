using Discord.Net;
using SylvanBot.Application.Features.Rps;

namespace SylvanBot.Features.Rps;

public sealed class RpsExpiryWorker(DiscordSocketClient client, RpsGames games, ILogger logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (RpsMatch match in await games.PendingCardsAsync(stoppingToken))
                {
                    if (client.GetGuild(match.GuildId)?.IsConnected != true)
                        continue;

                    try
                    {
                        await RepairAsync(match, stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.Warning(ex, "Could not close RPS card {MatchId}; will retry", match.Id);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.Error(ex, "Could not check expiring RPS challenges");
            }

            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }

    private async Task RepairAsync(RpsMatch match, CancellationToken ct)
    {
        RequestOptions options = new RequestOptions { CancelToken = ct };
        var messageId = match.MessageId;

        if (messageId is null)
            await games.DeferCardSearchAsync(match, ct);

        try
        {
            IMessageChannel? channel = (IMessageChannel?)await client.Rest.GetChannelAsync(match.ChannelId, options);
            if (channel is null)
            {
                await games.MarkCardClosedAsync(match.Id, messageId, ct);
                return;
            }

            if (messageId is null)
            {
                DotNext.Optional<ulong> found = await FindPostAsync(channel, match, options);

                if (!found.HasValue)
                    return;

                messageId = found.Value;
                await games.RecordMessageAsync(match.Id, found.Value, ct);
            }

            await RpsModule.CloseCardAsync(channel, messageId.Value, match, ct);
        }
        catch (HttpException ex) when (ex.DiscordCode is DiscordErrorCode.UnknownMessage or DiscordErrorCode.UnknownChannel)
        {
            // The card or its channel has already been deleted.
        }

        await games.MarkCardClosedAsync(match.Id, messageId, ct);
    }

    private async Task<DotNext.Optional<ulong>> FindPostAsync(IMessageChannel channel, RpsMatch match, RequestOptions options)
    {
        var start = SnowflakeUtils.ToSnowflake(match.ExpiresAt - RpsMatch.Lifetime) - 1;
        var cancel = RpsModule.CancelId(match.Id);

        IAsyncEnumerable<IReadOnlyCollection<IMessage>> pages = channel.GetMessagesAsync(start, Direction.After, int.MaxValue, options: options);

        await foreach (IReadOnlyCollection<IMessage> page in pages.WithCancellation(options.CancelToken))
        {
            var reachedExpiry = false;

            foreach (IMessage post in page)
            {
                reachedExpiry |= post.Timestamp > match.ExpiresAt;

                if (post is IUserMessage message
                    && post.Author.Id == client.CurrentUser.Id
                    && message.Components
                        .OfType<ActionRowComponent>()
                        .SelectMany(row => row.Components)
                        .OfType<ButtonComponent>()
                        .Any(button => string.Equals(button.CustomId, cancel, StringComparison.Ordinal)))

                    return post.Id;
            }

            if (reachedExpiry)
                break;
        }

        return default;
    }
}
