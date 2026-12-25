namespace SylvanBot.Application.Features.SylvanMail;

public sealed record SylvanMailReply(string Content)
{
    public static SylvanMailReply? Parse(string content, ulong botId, bool replyToBot, bool replyPingEnabled)
    {
        string mention = $"<@{botId}>";
        string nicknameMention = $"<@!{botId}>";

        bool explicitMention =
            content.Contains(mention, StringComparison.Ordinal)
            || content.Contains(nicknameMention, StringComparison.Ordinal);

        if (explicitMention)
        {
            string body = content
                .Replace(mention, string.Empty, StringComparison.Ordinal)
                .Replace(nicknameMention, string.Empty, StringComparison.Ordinal)
                .Trim();

            return new SylvanMailReply(Content: body);
        }

        return replyToBot && replyPingEnabled ? new SylvanMailReply(Content: content) : null;
    }
}