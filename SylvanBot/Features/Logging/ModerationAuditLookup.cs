using Discord.Rest;
using Sylvan.Shared;

namespace SylvanBot.Features.Logging;

public sealed class ModerationAuditLookup(DiscordSocketClient discordClient, ILogger logger)
{
    private readonly ILogger _logger = logger.ForContext<ModerationAuditLookup>();

    public async Task<Option<ulong>> TryGetBulkDeleteModeratorAsync(
        ulong guildId,
        ulong channelId,
        int originalMessageCount,
        Option<ulong> soleAuthorId,
        DateTimeOffset deletedAt,
        CancellationToken ct)
    {
        SocketGuild? guild = discordClient.GetGuild(guildId);

        if (guild?.CurrentUser.GuildPermissions.ViewAuditLog != true)
            return default;

        using CancellationTokenSource lookupTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lookupTimeout.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            RequestOptions request = new RequestOptions { CancelToken = lookupTimeout.Token };

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(TimeSpan.FromSeconds(attempt), lookupTimeout.Token);

                RestAuditLogEntry[] matchingEntries = await FindBulkDeleteEntriesAsync(
                    guild,
                    channelId,
                    originalMessageCount,
                    deletedAt,
                    request);

                if (matchingEntries is [{ User.Id: var moderatorId }])
                    return new Some<ulong>(moderatorId);

                bool canMatchBan = attempt == 2 && matchingEntries.Length == 0;

                if (!canMatchBan || soleAuthorId is not Some<ulong>(var authorId))
                    continue;

                return await FindBanModeratorAsync(guild, authorId, deletedAt, request);
            }

            _logger.Debug(
                "No unique audit match for bulk deletion in guild {GuildId}, channel {ChannelId}",
                guildId,
                channelId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (lookupTimeout.IsCancellationRequested)
        {
            _logger.Debug(
                "Audit lookup timed out for bulk deletion in guild {GuildId}, channel {ChannelId}",
                guildId,
                channelId);
        }
        catch (Exception ex)
        {
            _logger.Warning(
                ex,
                "Failed to read audit log for bulk deletion in guild {GuildId}, channel {ChannelId}",
                guildId,
                channelId);
        }

        return default;
    }

    private static async Task<RestAuditLogEntry[]> FindBulkDeleteEntriesAsync(
        SocketGuild guild,
        ulong channelId,
        int originalMessageCount,
        DateTimeOffset deletedAt,
        RequestOptions request)
    {
        IEnumerable<RestAuditLogEntry> bulkEntries = await guild
            .GetAuditLogsAsync(limit: 20, request, actionType: ActionType.MessageBulkDeleted)
            .FlattenAsync();

        return bulkEntries
            .Where(entry => Math.Abs((entry.CreatedAt - deletedAt).TotalSeconds) <= 10
                && entry.Data is MessageBulkDeleteAuditLogData data
                && data.ChannelId == channelId
                && data.MessageCount == originalMessageCount)
            .ToArray();
    }

    private static async Task<Option<ulong>> FindBanModeratorAsync(
        SocketGuild guild,
        ulong authorId,
        DateTimeOffset deletedAt,
        RequestOptions request)
    {
        IEnumerable<RestAuditLogEntry> entries = await guild
            .GetAuditLogsAsync(limit: 20, request, actionType: ActionType.Ban)
            .FlattenAsync();

        RestAuditLogEntry[] matchingEntries = entries
            .Where(entry => Math.Abs((entry.CreatedAt - deletedAt).TotalSeconds) <= 10
                && entry.Data is BanAuditLogData data
                && data.Target?.Id == authorId)
            .ToArray();

        return matchingEntries is [{ User.Id: var moderatorId }]
            ? new Some<ulong>(moderatorId)
            : default;
    }
}