using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Logging;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.Logging;

public sealed class LoggingScopeResolver(DiscordSocketClient discordClient, IDbContextFactory<BotDbContext> dbContextFactory, ILogger logger)
{
    private readonly ILogger _logger = logger.ForContext<LoggingScopeResolver>();

    public async Task<IMessageChannel?> GetMemberLogChannelAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await dbContextFactory.CreateDbContextAsync(ct);

        LoggingConfiguration? configuration = await db.LoggingConfigurations
            .AsNoTracking()
            .SingleOrDefaultAsync(configuration => configuration.GuildId == guildId, cancellationToken: ct);

        if (configuration is not { Enabled: true, MemberLogChannelId: { } channelId })
            return null;

        SocketChannel channel = discordClient.GetChannel(channelId);

        if (channel is IMessageChannel messageChannel && channel is IGuildChannel guildChannel && guildChannel.GuildId == guildId)
            return messageChannel;

        _logger.Warning("Member log channel {ChannelId} is unavailable in guild {GuildId}", channelId, guildId);

        return null;
    }

    public async Task<IMessageChannel?> GetLogChannelAsync(ulong guildId, IChannel sourceChannel, bool forEdits, CancellationToken ct)
    {
        LoggingConfiguration? configuration = await GetConfigurationAsync(guildId: guildId, sourceChannel: sourceChannel, ct: ct);
        var destinationChannelId = forEdits ? configuration?.EditLogChannelId : configuration?.DeleteLogChannelId;

        if (destinationChannelId is null)
            return null;

        IMessageChannel? logChannel = discordClient.GetChannel(destinationChannelId.Value) as IMessageChannel;
        var belongsToGuild = logChannel is IGuildChannel guildChannel && guildChannel.GuildId == guildId;

        if (belongsToGuild)
            return logChannel;

        _logger.Warning(
            "Moderation log channel {ChannelId} is unavailable in guild {GuildId} for {EventKind} in channel {SourceChannelId}",
            destinationChannelId,
            guildId,
            forEdits ? "edit" : "delete",
            sourceChannel.Id);

        return null;
    }

    public async Task<LoggingConfiguration?> GetConfigurationAsync(ulong guildId, IChannel sourceChannel, CancellationToken ct)
    {
        List<ulong> scopeIds = [sourceChannel.Id];
        IChannel parentChannel = sourceChannel;

        if (sourceChannel is SocketThreadChannel threadChannel)
        {
            parentChannel = threadChannel.ParentChannel;
            scopeIds.Add(parentChannel.Id);
        }

        if (parentChannel is INestedChannel { CategoryId: { } categoryId })
            scopeIds.Add(categoryId);

        await using BotDbContext db = await dbContextFactory.CreateDbContextAsync(ct);

        LoggingConfiguration? configuration = await db.LoggingConfigurations
            .AsNoTracking()
            .SingleOrDefaultAsync(configuration => configuration.GuildId == guildId, cancellationToken: ct);

        var enabled =
            configuration is { Enabled: true } && (configuration.EditLogChannelId is not null || configuration.DeleteLogChannelId is not null);

        if (!enabled || configuration is null)
            return null;

        var outputChannel = scopeIds.Contains(configuration.DeleteLogChannelId ?? 0) || scopeIds.Contains(configuration.EditLogChannelId ?? 0);

        var excluded = await db.LoggingExcludedChannels
            .AsNoTracking()
            .AnyAsync(channel => channel.GuildId == guildId && scopeIds.Contains(channel.ChannelId), cancellationToken: ct);

        return outputChannel || excluded ? null : configuration;
    }
}