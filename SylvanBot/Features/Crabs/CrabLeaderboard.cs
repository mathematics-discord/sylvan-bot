using System.Collections.Concurrent;
using Discord.Net;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Crabs;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Gateway;

namespace SylvanBot.Features.Crabs;

public sealed class CrabLeaderboard(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contexts,
    CrabGame game,
    ILogger logger) : BackgroundService, IDiscordGatewayHandler
{
    private readonly ConcurrentDictionary<ulong, CrabSettings> _channels = new ConcurrentDictionary<ulong, CrabSettings>();
    private readonly ConcurrentDictionary<ulong, byte> _pending = new ConcurrentDictionary<ulong, byte>();
    private readonly SemaphoreSlim _updates = new SemaphoreSlim(1, 1);

    public async Task InitializeAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        CrabSettings[] boards = await db.CrabSettings
            .AsNoTracking()
            .ToArrayAsync(ct);

        foreach (CrabSettings board in boards)
            _channels[board.ChannelId] = board;

        client.GuildAvailable += AvailableAsync;
        client.MessageReceived += ReceivedAsync;
        client.MessageDeleted += DeletedAsync;
    }

    public void Unsubscribe()
    {
        client.GuildAvailable -= AvailableAsync;
        client.MessageReceived -= ReceivedAsync;
        client.MessageDeleted -= DeletedAsync;
    }

    public void Refresh(ulong guildId) => _pending.TryAdd(guildId, 0);

    private Task AvailableAsync(SocketGuild guild)
    {
        Refresh(guild.Id);
        return Task.CompletedTask;
    }

    private Task ReceivedAsync(SocketMessage message)
    {
        if (!_channels.TryGetValue(message.Channel.Id, out CrabSettings? board))
            return Task.CompletedTask;

        // The command schedules its own refresh after sending the last crab.
        var fromCrabs = message.Author.Id == client.CurrentUser.Id
                        && (message.Content.StartsWith(CrabPresentation.Heading, StringComparison.Ordinal)
                            || message.Content.StartsWith(CrabPresentation.Call, StringComparison.Ordinal));
        if (!fromCrabs)
            Refresh(board.GuildId);

        return Task.CompletedTask;
    }

    private Task DeletedAsync(Cacheable<IMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel)
    {
        if (_channels.TryGetValue(channel.Id, out CrabSettings? board) && message.Id == board.MessageId)
            Refresh(board.GuildId);

        return Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Coalesce bursts of channel activity without doing Discord or database I/O on the gateway.
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var guildId in _pending.Keys)
            {
                _pending.TryRemove(guildId, out _);
                try
                {
                    await UpdateAsync(guildId, default, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.Warning(ex, "Could not refresh the crab leaderboard in guild {GuildId}", guildId);
                }
            }
        }
    }

    public Task ConfigureAsync(ITextChannel channel, CancellationToken ct) =>
        UpdateAsync(channel.GuildId, new DotNext.Optional<ITextChannel>(channel), ct);

    private async Task UpdateAsync(ulong guildId, DotNext.Optional<ITextChannel> destination, CancellationToken ct)
    {
        await _updates.WaitAsync(ct);
        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabSettings? board = await db.CrabSettings.FindAsync([guildId], ct);
            var oldChannelId = board?.ChannelId ?? 0;
            var oldMessageId = board?.MessageId ?? 0;

            if (destination.HasValue)
            {
                var channelId = destination.Value.Id;
                if (await db.AnnouncementSettings.AnyAsync(row => row.ChannelId == channelId, ct))
                    throw new BotCommandException("Choose a different channel. The announcement buttons already occupy the last message here.");

                if (board is null)
                {
                    board = new CrabSettings { GuildId = guildId };
                    db.CrabSettings.Add(board);
                }

                board.ChannelId = channelId;
                if (channelId != oldChannelId)
                    board.MessageId = 0;

                await db.SaveChangesAsync(ct);
                _channels.TryRemove(oldChannelId, out _);
                _channels[channelId] = board;
            }

            if (board is null)
                return;

            ITextChannel? channel = destination.ValueOrDefault ?? client.GetChannel(board.ChannelId) as ITextChannel;
            if (channel is null)
                return;

            RequestOptions options = new RequestOptions { CancelToken = ct };
            try
            {
                var text = CrabPresentation.Leaderboard(await game.LeaderboardAsync(guildId, ct));
                IUserMessage post = await channel.SendMessageAsync(text, options: options, allowedMentions: AllowedMentions.None);
                board.MessageId = post.Id;
                await db.SaveChangesAsync(ct);
                _channels[channel.Id] = board;
            }
            catch (Exception ex) when (destination.HasValue && !ct.IsCancellationRequested)
            {
                throw new BotCommandException("The channel was saved, but I couldn't confirm the new leaderboard.", ex);
            }

            if (oldMessageId != 0 && client.GetChannel(oldChannelId) is ITextChannel previous)
                await DeletePreviousAsync(previous, oldMessageId, options);
        }
        finally
        {
            _updates.Release();
        }
    }

    private async Task DeletePreviousAsync(ITextChannel channel, ulong messageId, RequestOptions options)
    {
        try
        {
            await channel.DeleteMessageAsync(messageId, options);
        }
        catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.UnknownMessage)
        {
            // A moderator already deleted the previous leaderboard.
        }
        catch (HttpException ex)
        {
            logger.Warning(ex, "Could not remove previous crab leaderboard {MessageId}", messageId);
        }
    }
}
