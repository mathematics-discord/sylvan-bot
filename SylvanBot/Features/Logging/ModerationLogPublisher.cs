using System.Globalization;
using SylvanBot.Application.Features.Logging;
using SylvanBot.Application.Features.MessageCache;

namespace SylvanBot.Features.Logging;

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

        await SendLogAsync(logChannel, [], ct, MemberLogFormatter.Format(entry));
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
        IMessageChannel? logChannel = await scope.GetLogChannelAsync(guildId, sourceChannel, forEdits: true, ct);

        if (logChannel is null || expiresAtUtc <= DateTimeOffset.UtcNow)
            return;

        ModerationLogComponents.ModerationLogMessage compactLog = ModerationLogComponents.BuildEditLog(
            messageJumpUrl,
            sourceChannel.Id,
            authorId,
            beforeContent,
            afterContent);

        await SendLogAsync(logChannel, compactLog.Attachments, ct, components: compactLog.Components);
    }

    public async Task<bool> PublishDeletionAsync(
        ulong guildId,
        IMessageChannel sourceChannel,
        CachedMessageSnapshot deletedMessage,
        CancellationToken ct)
    {
        ulong messageId = deletedMessage.MessageId;

        ct.ThrowIfCancellationRequested();
        IMessageChannel? logChannel = await scope.GetLogChannelAsync(guildId, sourceChannel, forEdits: false, ct);

        if (logChannel is null)
            return false;

        List<DownloadedAttachment> attachments = [];
        string? precedingMessageJumpUrl = await TryGetPrecedingMessageJumpUrlAsync(sourceChannel, messageId, ct);
        int omittedAttachmentCount;

        using (CancellationTokenSource downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            downloadTimeout.CancelAfter(TimeSpan.FromSeconds(10));

            omittedAttachmentCount = await DownloadAttachmentsAsync(
                deletedMessage,
                attachments,
                downloadTimeout.Token);
        }

        ct.ThrowIfCancellationRequested();

        ModerationLogComponents.ModerationLogMessage compactLog = ModerationLogComponents.BuildDeleteLog(
            sourceChannel.Id,
            deletedMessage.AuthorId,
            precedingMessageJumpUrl,
            deletedMessage.Content,
            attachments,
            omittedAttachmentCount);

        if (deletedMessage.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            return false;

        await SendLogAsync(logChannel, compactLog.Attachments, ct, components: compactLog.Components);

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
            guildChannel.GuildId,
            sourceChannel,
            forEdits: false,
            ct);

        if (logChannel is null)
            return false;

        ulong? moderatorId = await audit.TryGetBulkDeleteModeratorAsync(
            guildChannel.GuildId,
            sourceChannel.Id,
            originalMessageCount,
            soleAuthorId,
            deletedAt,
            ct);

        string timestamp = ModerationLogComponents.FormatTimestamp(deletedAt);

        string text = moderatorId is { } actorId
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

        ulong[] authors = retained
            .Select(message => message.AuthorId)
            .Distinct()
            .ToArray();

        using CancellationTokenSource usernameTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        usernameTimeout.CancelAfter(TimeSpan.FromSeconds(10));

        foreach (ulong authorId in authors)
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


            usernames[authorId] = author?.Username ?? authorId.ToString(CultureInfo.InvariantCulture);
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

        string heading = $"{text}\nAffected:";
        string summary = heading;
        IReadOnlyCollection<DownloadedAttachment> attachments = [transcript];

        foreach (ulong authorId in affected)
        {
            string mention = $" <@{authorId}>";

            if (summary.Length + mention.Length > DiscordConfig.MaxMessageSize)
            {
                await SendLogAsync(logChannel, attachments, ct, summary);
                attachments = [];
                summary = heading;
            }

            summary += mention;
        }

        await SendLogAsync(logChannel, attachments, ct, summary);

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
                text,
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
                    new MemoryStream(attachment.Bytes, writable: false),
                    attachment.FileName)));

            await logChannel.SendFilesAsync(
                files,
                text,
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
        int initialAttachmentCount = attachments.Count;

        long uploadedBytes = attachments.Sum(attachment => attachment.Bytes.LongLength);

        long remainingBytes = MaxUploadAttachmentBytes - uploadedBytes;

        IEnumerable<MessageAttachment> candidates = deletedMessage.Attachments
            .Take(_options.MaxAttachmentCountPerMessage);

        foreach (MessageAttachment attachment in candidates)
        {
            bool uploadLimitReached = attachments.Count >= MaxUploadAttachmentCount || remainingBytes <= 0 || ct.IsCancellationRequested;

            if (uploadLimitReached)
                break;

            long maxBytes = Math.Min(_options.MaxAttachmentBytesPerAttachment, remainingBytes);
            string? url = string.IsNullOrWhiteSpace(attachment.Url) ? attachment.ProxyUrl : attachment.Url;
            bool cannotDownload = attachment.Size > maxBytes || string.IsNullOrWhiteSpace(url);

            if (cannotDownload || string.IsNullOrWhiteSpace(url))
                continue;

            try
            {
                DotNext.Optional<byte[]> downloadResult = await AttachmentEvidenceDownloader.TryDownloadAsync(
                    httpClient,
                    url,
                    maxBytes,
                    _logger,
                    ct);

                if (downloadResult is { HasValue: true, Value: var bytes })
                {
                    string contentType = attachment.ContentType ?? "application/octet-stream";
                    string fileName = ModerationLogComponents.GetAttachmentFileName(attachments.Count + 1, contentType);
                    attachments.Add(new DownloadedAttachment(fileName, contentType, bytes));
                    remainingBytes -= bytes.LongLength;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _logger.Debug("Attachment download cancelled for deleted message {MessageId}", deletedMessage.MessageId);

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
                .GetMessagesAsync(deletedMessageId, Direction.Before, limit: 1, options: request)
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
            _logger.Debug("Preceding message lookup timed out for deleted message {MessageId}", deletedMessageId);

            return null;
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Failed to fetch preceding message for deleted message {MessageId}", deletedMessageId);

            return null;
        }
    }
}