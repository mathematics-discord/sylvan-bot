using System.Security.Cryptography;
using Discord.Net;
using SylvanBot.Application.Features.Rps;
using static Discord.DiscordErrorCode;

namespace SylvanBot.Features.Rps;

public sealed class RpsExpiryWorker(DiscordSocketClient client, RpsGames games, ILogger logger) : BackgroundService
{
    private static readonly Move[] Moves = Enum.GetValues<Move>();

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
                        logger.Warning(ex, "Could not finish processing RPS challenge {MatchId}", match.Id);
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
        ulong messageId = match.MessageId!.Value;

        IMessageChannel? channel;

        try
        {
            channel = (IMessageChannel?)await client.Rest.GetChannelAsync(match.ChannelId, options);
        }
        catch (HttpException ex) when (!ct.IsCancellationRequested && ex.DiscordCode == UnknownChannel)
        {
            channel = null;
        }

        bool playTimeout = channel is not null && match.Status == MatchStatus.Open;

        if (playTimeout)
        {
            Move move = Moves[RandomNumberGenerator.GetInt32(Moves.Length)];

            match = await games.RespondAsync(
                match.Id,
                match.GuildId,
                match.ChannelId,
                messageId,
                client.CurrentUser.Id,
                client.CurrentUser.Username,
                move,
                ct,
                timeoutReply: true);
        }

        await RpsModule.FinishCardAsync(channel, match, playTimeout, games, logger, ct);
    }
}