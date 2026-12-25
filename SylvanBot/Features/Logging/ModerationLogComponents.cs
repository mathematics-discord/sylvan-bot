using System.Globalization;

namespace SylvanBot.Features.Logging;

internal static class ModerationLogComponents
{
    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss'Z'";
    private const int MaxComponentTextLength = 4000;

    public static ModerationLogMessage BuildEditLog(
        string messageJumpUrl,
        ulong channelId,
        ulong authorId,
        string? beforeContent,
        string? afterContent
    )
    {
        string header = $"**Message Edit:** [Message]({messageJumpUrl}) by <@{authorId}> (`{authorId}`) in <#{channelId}>";
        string before = beforeContent ?? "*Unavailable*";
        string after = afterContent ?? "*Unavailable*";

        if (beforeContent is not null && afterContent is not null)
            (before, after) = MessageEditDiffer.BuildDiff(beforeContent, afterContent);

        int blockLength = (MaxComponentTextLength - header.Length - 1) / 2;

        string content =
            $"{CodeBlock(before, blockLength, ansi: true)}\n{CodeBlock(after, blockLength, ansi: true)}";

        MessageComponent components = new ComponentBuilderV2(
            new ContainerBuilder()
                .WithTextDisplay(new TextDisplayBuilder().WithContent(header))
                .WithSeparator(new SeparatorBuilder())
                .WithTextDisplay(new TextDisplayBuilder().WithContent(content))
        ).Build();

        return new ModerationLogMessage(components, ImmutableArray<DownloadedAttachment>.Empty);
    }

    public static ModerationLogMessage BuildDeleteLog(
        ulong channelId,
        ulong authorId,
        string? precedingMessageJumpUrl,
        string content,
        IReadOnlyCollection<DownloadedAttachment> attachments,
        int omittedAttachmentCount = 0
    )
    {
        string author = $"<@{authorId}> (`{authorId}`)";
        string header = $"**Message Delete:** {author} in <#{channelId}>";

        if (!string.IsNullOrWhiteSpace(precedingMessageJumpUrl))
            header += $" • [Preceding message]({precedingMessageJumpUrl})";

        string attachmentNotice =
            omittedAttachmentCount > 0 ? $"\n*{omittedAttachmentCount} attachment(s) omitted (download failures or limits).*" : string.Empty;

        int contentLength = MaxComponentTextLength - header.Length - attachmentNotice.Length;
        string contentBlock = string.IsNullOrWhiteSpace(content) ? string.Empty : CodeBlock(content, contentLength, ansi: false);
        string body = (contentBlock + attachmentNotice).TrimStart('\n');

        ContainerBuilder container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder().WithContent(header));

        if (body.Length > 0)

            container.WithSeparator(new SeparatorBuilder())
                .WithTextDisplay(new TextDisplayBuilder().WithContent(body));


        if (attachments.Count > 0)
            AddAttachmentComponents(container, attachments);

        return new ModerationLogMessage(new ComponentBuilderV2(container).Build(), attachments);
    }

    public static string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);

    public static string GetAttachmentFileName(int index, string contentType) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "evidence-{0}{1}",
            index,
            contentType.ToLowerInvariant() switch
            {
                "image/jpeg" => ".jpg",
                "image/png" => ".png",
                "image/gif" => ".gif",
                "image/webp" => ".webp",
                "video/mp4" => ".mp4",
                "video/webm" => ".webm",
                "video/quicktime" => ".mov",
                _ => ".bin",
            }
        );

    private static void AddAttachmentComponents(ContainerBuilder container, IReadOnlyCollection<DownloadedAttachment> attachments)
    {
        container.WithSeparator(new SeparatorBuilder());

        ImmutableArray<DownloadedAttachment> mediaAttachments = attachments.Where(IsMediaAttachment).ToImmutableArray();

        if (mediaAttachments.Length > 0)
        {
            MediaGalleryBuilder gallery = new MediaGalleryBuilder();

            foreach (DownloadedAttachment attachment in mediaAttachments)
                gallery.AddItem(new MediaGalleryItemProperties { Media = new UnfurledMediaItemProperties(attachment.Url) });

            container.WithMediaGallery(gallery);
        }

        IEnumerable<DownloadedAttachment> fileAttachments = attachments.Where(attachment => !IsMediaAttachment(attachment));

        foreach (DownloadedAttachment attachment in fileAttachments)
            container.WithFile(new FileComponentBuilder().WithFile(new UnfurledMediaItemProperties(attachment.Url)));
    }

    private static bool IsMediaAttachment(DownloadedAttachment attachment) =>
        attachment.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
        || attachment.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);

    private static string CodeBlock(string value, int maxLength, bool ansi)
    {
        string opening = ansi ? "```ansi\n" : "```";
        string closing = ansi ? "\n```" : "```";
        string sanitized = value.Replace("```", "`\u200b``", StringComparison.Ordinal);
        int contentLength = maxLength - opening.Length - closing.Length;

        if (sanitized.Length <= contentLength)
            return $"{opening}{sanitized}{closing}";

        const string notice = "\n[Content truncated]";
        string reset = ansi ? "\e[0m" : string.Empty;
        int prefixLength = contentLength - notice.Length - reset.Length;

        if (ansi)
        {
            int escapeStart = sanitized.LastIndexOf(value: '\e', prefixLength - 1);
            bool cutsEscapeSequence = escapeStart >= 0 && sanitized.IndexOf(value: 'm', escapeStart) >= prefixLength;

            if (cutsEscapeSequence)
                prefixLength = escapeStart;
        }

        bool cutsSurrogatePair = prefixLength > 0 && char.IsHighSurrogate(sanitized[prefixLength - 1]);

        if (cutsSurrogatePair)
            prefixLength--;

        sanitized = $"{sanitized.AsSpan(start: 0, prefixLength)}{reset}{notice}";

        return $"{opening}{sanitized}{closing}";
    }

    internal sealed record ModerationLogMessage(MessageComponent Components, IReadOnlyCollection<DownloadedAttachment> Attachments);

    internal sealed record DownloadedAttachment(string FileName, string ContentType, byte[] Bytes)
    {
        public string Url => $"attachment://{FileName}";
    }
}