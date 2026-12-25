using System.Collections.Immutable;

namespace SylvanBot.Application.Features.SylvanMail;

public static class SylvanMailContent
{
    private const int MaxAttachmentBytes = 8 * 1024 * 1024;

    public static Optional<string> ValidationError(SylvanMailMessage message)
    {
        if (message.UnsupportedContent)
            return
                "Not relayed: stickers, polls, voice messages, forwards and interactive content are unsupported. Send text or ordinary attachments.";

        long totalBytes = message.Attachments
            .Sum(item => (long)item.Size);

        bool oversized = message.Attachments
            .Any(item => item.Size is < 0 or > MaxAttachmentBytes);

        bool exceedsLimits = message.Content.Length > 16000 || message.Attachments.Length > 10 || oversized || totalBytes > 24 * 1024 * 1024;

        if (exceedsLimits)
            return "Not relayed: maximum 16,000 text characters, 10 attachments, 8 MiB per file and 24 MiB total.";

        if (string.IsNullOrWhiteSpace(message.Content) && message.Attachments.IsEmpty)
            return "Not relayed: no supported text or attachments remain after removing Sylvan's mention.";

        return default;
    }

    internal static ImmutableArray<string> SplitContent(string content, int size)
    {
        ImmutableArray<string>.Builder chunks = ImmutableArray.CreateBuilder<string>();
        int index = 0;

        while (index < content.Length)
        {
            int length = Math.Min(size, content.Length - index);

            if (index + length < content.Length && char.IsHighSurrogate(content[(index + length) - 1]))
                length--;

            chunks.Add(content.Substring(index, length));
            index += length;
        }

        return chunks.ToImmutable();
    }
}