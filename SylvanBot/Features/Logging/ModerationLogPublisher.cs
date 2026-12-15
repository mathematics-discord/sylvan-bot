using SylvanBot.Application.Features.MessageCache;
using SylvanBot.Application.Features.Logging;

namespace SylvanBot.Features.Logging;

using DotNext;
using DownloadedAttachment = ModerationLogComponents.DownloadedAttachment;

public sealed class ModerationLogPublisher(
    DiscordSocketClient client,
    LoggingScopeResolver scope,
    ModerationAuditLookup audit,
    HttpClient httpClient,
    IOptions<LoggingOptions> options,
    ILogger logger
)
{
    private const MessageFlags CompactLogMessageFlags = MessageFlags.ComponentsV2 | MessageFlags.SuppressNotification;
    private const int MaxUploadAttachmentCount = 10;
    private const long MaxUploadAttachmentBytes = 8 * 1024 * 1024;

    private readonly ILogger _logger = logger.ForContext<ModerationLogPublisher>();
    private readonly LoggingOptions _options = options.Value;

    public async Task PublishMemberAsync(MemberLogEntry entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IMessageChannel? logChannel = await scope.GetMemberLogChannelAsync(entry.GuildId, ct);

        if (logChannel is null)
            return;

        await SendLogAsync(logChannel, [], ct, text: MemberLogFormatter.Format(entry));
    }

    public async Task PublishEditAsync(
        ulong guildId,
        IChannel sourceChannel,
        ulong authorId,
        string messageJumpUrl,
        string? beforeContent,
        string afterContent,
        DateTimeOffset expiresAtUtc,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IMessageChannel? logChannel = await scope.GetLogChannelAsync(guildId: guildId, sourceChannel: sourceChannel, forEdits: true, ct: ct);

        if (logChannel is null || expiresAtUtc <= DateTimeOffset.UtcNow)
            return;

        ModerationLogComponents.ModerationLogMessage compactLog = ModerationLogComponents.BuildEditLog(
            messageJumpUrl: messageJumpUrl,
            channelId: sourceChannel.Id,
            authorId: authorId,
            beforeContent: beforeContent,
            afterContent: afterContent);

        await SendLogAsync(logChannel: logChannel, attachments: compactLog.Attachments, ct: ct, components: compactLog.Components);
    }

    public async Task<bool> PublishDeletionAsync(
        ulong guildId,
        IMessageChannel sourceChannel,
        CachedMessageSnapshot deletedMessage,
        CancellationToken ct)
    {
        var messageId = deletedMessage.MessageId;

        ct.ThrowIfCancellationRequested();
        IMessageChannel? logChannel = await scope.GetLogChannelAsync(guildId: guildId, sourceChannel: sourceChannel, forEdits: false, ct: ct);

        if (logChannel is null)
            return false;

        List<DownloadedAttachment> attachments = [];
        var precedingMessageJumpUrl = await TryGetPrecedingMessageJumpUrlAsync(sourceChannel: sourceChannel, deletedMessageId: messageId, ct: ct);
        int omittedAttachmentCount;

        using (CancellationTokenSource downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            downloadTimeout.CancelAfter(TimeSpan.FromSeconds(10));

            omittedAttachmentCount = await DownloadAttachmentsAsync(
                deletedMessage: deletedMessage,
                attachments: attachments,
                ct: downloadTimeout.Token);
        }

        ct.ThrowIfCancellationRequested();

        ModerationLogComponents.ModerationLogMessage compactLog = ModerationLogComponents.BuildDeleteLog(
            channelId: sourceChannel.Id,
            authorId: deletedMessage.AuthorId,
            precedingMessageJumpUrl: precedingMessageJumpUrl,
            content: deletedMessage.Content,
            attachments: attachments,
            omittedAttachmentCount: omittedAttachmentCount);

        if (deletedMessage.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            return false;

        await SendLogAsync(logChannel: logChannel, attachments: compactLog.Attachments, ct: ct, components: compactLog.Components);

        return true;
    }

    public async Task<bool> PublishBulkDeletionAsync(
        IReadOnlyCollection<CachedMessageSnapshot> messages,
        IMessageChannel sourceChannel,
        int originalMessageCount,
        ulong? soleAuthorId,
        DateTimeOffset deletedAt,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (sourceChannel is not IGuildChannel guildChannel)
            return false;

        IMessageChannel? logChannel = await scope.GetLogChannelAsync(
            guildId: guildChannel.GuildId,
            sourceChannel: sourceChannel,
            forEdits: false,
            ct: ct);

        if (logChannel is null)
            return false;

        var moderatorId = await audit.TryGetBulkDeleteModeratorAsync(
            guildId: guildChannel.GuildId,
            channelId: sourceChannel.Id,
            originalMessageCount: originalMessageCount,
            soleAuthorId: soleAuthorId,
            deletedAt: deletedAt,
            ct: ct);

        var timestamp = ModerationLogComponents.FormatTimestamp(deletedAt);

        var text = moderatorId is { } actorId
            ? $"Bulk delete in <#{sourceChannel.Id}> by <@{actorId}> at {timestamp}."
            : $"Bulk delete in <#{sourceChannel.Id}> at {timestamp}. Moderator could not be determined.";

        ImmutableArray<CachedMessageSnapshot> retained = messages
            .Where(message => message.ExpiresAtUtc > DateTimeOffset.UtcNow)
            .OrderBy(message => message.CreatedAtUtc)
            .ThenBy(message => message.MessageId)
            .ToImmutableArray();

        if (retained.IsEmpty)
            return false;

        Dictionary<ulong, string> usernames = new Dictionary<ulong, string>();

        var authors = retained
            .Select(message => message.AuthorId)
            .Distinct()
            .ToArray();

        using CancellationTokenSource usernameTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        usernameTimeout.CancelAfter(TimeSpan.FromSeconds(10));

        foreach (var authorId in authors)
        {
            IUser? author = client.GetUser(authorId);

            if (author is null && !usernameTimeout.IsCancellationRequested)

                try
                {
                    author = await client.Rest.GetUserAsync(
                        authorId,
                        new RequestOptions { CancelToken = usernameTimeout.Token, RetryMode = RetryMode.AlwaysFail });
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _logger.Warning("Bulk deletion author lookup failed for {AuthorId}: {ExceptionType}", authorId, exception.GetType().Name);
                }


            usernames[authorId] = author?.Username ?? authorId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        CachedMessageSnapshot[] included = retained
            .Where(message => message.ExpiresAtUtc > DateTimeOffset.UtcNow)
            .ToArray();

        if (included.Length == 0)
            return false;

        (DateTimeOffset CreatedAtUtc, string Name, string, string Content)[] rows = included
            .Select(message => (message.CreatedAtUtc, sourceChannel.Name, usernames[message.AuthorId], message.Content))
            .ToArray();
        DownloadedAttachment transcript = new DownloadedAttachment("bulk-delete.txt", "text/plain; charset=utf-8", BulkDeleteTranscript.Create(rows));

        IEnumerable<ulong> affected = included
            .Select(message => message.AuthorId)
            .Distinct();
        var heading = $"{text}\nAffected:";
        var summary = heading;
        IReadOnlyCollection<DownloadedAttachment> attachments = [transcript];
        foreach (var authorId in affected)
        {
            var mention = $" <@{authorId}>";
            if (summary.Length + mention.Length > DiscordConfig.MaxMessageSize)
            {
                await SendLogAsync(logChannel, attachments, ct, text: summary);
                attachments = [];
                summary = heading;
            }

            summary += mention;
        }

        await SendLogAsync(logChannel, attachments, ct, text: summary);

        return true;
    }

    private static async Task SendLogAsync(
        IMessageChannel logChannel,
        IReadOnlyCollection<DownloadedAttachment> attachments,
        CancellationToken ct,
        string? text = null,
        MessageComponent? components = null)
    {
        ct.ThrowIfCancellationRequested();
        MessageFlags flags = components is null ? MessageFlags.SuppressNotification : CompactLogMessageFlags;
        RequestOptions request = new RequestOptions { CancelToken = ct };

        if (attachments.Count == 0)
        {
            await logChannel.SendMessageAsync(
                text: text,
                options: request,
                allowedMentions: AllowedMentions.None,
                components: components,
                flags: flags);

            return;
        }

        List<FileAttachment> files = [];

        try
        {
            files.AddRange(
                attachments.Select(attachment => new FileAttachment(
                    stream: new MemoryStream(buffer: attachment.Bytes, writable: false),
                    fileName: attachment.FileName)));

            await logChannel.SendFilesAsync(
                attachments: files,
                text: text,
                options: request,
                allowedMentions: AllowedMentions.None,
                components: components,
                flags: flags);
        }
        finally
        {
            foreach (FileAttachment file in files)
                file.Dispose();
        }
    }

    private async Task<int> DownloadAttachmentsAsync(
        CachedMessageSnapshot deletedMessage,
        List<DownloadedAttachment> attachments,
        CancellationToken ct)
    {
        var initialAttachmentCount = attachments.Count;

        var uploadedBytes = attachments.Sum(attachment => attachment.Bytes.LongLength);

        var remainingBytes = MaxUploadAttachmentBytes - uploadedBytes;

        IEnumerable<MessageAttachment> candidates = deletedMessage.Attachments
            .Take(_options.MaxAttachmentCountPerMessage);

        foreach (MessageAttachment attachment in candidates)
        {
            var uploadLimitReached = attachments.Count >= MaxUploadAttachmentCount || remainingBytes <= 0 || ct.IsCancellationRequested;

            if (uploadLimitReached)
                break;

            var maxBytes = Math.Min(val1: _options.MaxAttachmentBytesPerAttachment, val2: remainingBytes);
            var url = string.IsNullOrWhiteSpace(attachment.Url) ? attachment.ProxyUrl : attachment.Url;
            var cannotDownload = attachment.Size > maxBytes || string.IsNullOrWhiteSpace(url);

            if (cannotDownload || string.IsNullOrWhiteSpace(url))
                continue;

            try
            {
                Optional<byte[]> downloadResult = await AttachmentEvidenceDownloader.TryDownloadAsync(
                    httpClient: httpClient,
                    url: url,
                    maxBytes: maxBytes,
                    logger: _logger,
                    ct: ct);

                if (downloadResult is { HasValue: true, Value: var bytes })
                {
                    var contentType = attachment.ContentType ?? "application/octet-stream";
                    var fileName = ModerationLogComponents.GetAttachmentFileName(attachments.Count + 1, contentType: contentType);
                    attachments.Add(new DownloadedAttachment(FileName: fileName, ContentType: contentType, Bytes: bytes));
                    remainingBytes -= bytes.LongLength;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _logger.Debug("Attachment download cancelled for deleted message {MessageId}", propertyValue: deletedMessage.MessageId);

                break;
            }
        }

        return deletedMessage.Attachments.Length - (attachments.Count - initialAttachmentCount);
    }

    private async Task<string?> TryGetPrecedingMessageJumpUrlAsync(IMessageChannel sourceChannel, ulong deletedMessageId, CancellationToken ct)
    {
        using CancellationTokenSource lookupTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lookupTimeout.CancelAfter(TimeSpan.FromSeconds(2));

        try
        {
            RequestOptions request = new RequestOptions { CancelToken = lookupTimeout.Token };

            IEnumerable<IMessage> messages = await sourceChannel
                .GetMessagesAsync(fromMessageId: deletedMessageId, dir: Direction.Before, limit: 1, options: request)
                .FlattenAsync();

            IMessage? precedingMessage = messages.FirstOrDefault();

            return precedingMessage?.GetJumpUrl();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (lookupTimeout.IsCancellationRequested)
        {
            _logger.Debug("Preceding message lookup timed out for deleted message {MessageId}", propertyValue: deletedMessageId);

            return null;
        }
        catch (Exception ex)
        {
            _logger.Debug(exception: ex, "Failed to fetch preceding message for deleted message {MessageId}", propertyValue: deletedMessageId);

            return null;
        }
    }
}
