namespace SylvanBot.Application.Features.SylvanMail;

public static class SylvanMailReply
{
    public const string Anonymous = "\U0001F574";
    public const string Signed = "\U0001F9CD";
    public const string Cancel = "\u274C";

    public static string Prefix(string control, string username) => control switch
    {
        Anonymous => "From staff: ",
        Signed => $"From {username}: ",
        _ => throw new ArgumentOutOfRangeException(nameof(control)),
    };

    public static DateTimeOffset Expires(DateTimeOffset created) => created.AddMinutes(30);

    public static bool CanRegister(DateTimeOffset created, DateTimeOffset started, DateTimeOffset now) =>
        created >= started && now < Expires(created);

    public static bool Pending(Dictionary<ulong, DraftStatus> drafts, ulong id, DateTimeOffset expiry, DateTimeOffset now) =>
        now < expiry && drafts.TryGetValue(id, out DraftStatus status) && status == DraftStatus.Pending;

    public static bool Consume(Dictionary<ulong, DraftStatus> drafts, ulong id, DateTimeOffset expiry, DateTimeOffset now)
    {
        if (!Pending(drafts, id, expiry, now))
            return false;

        drafts[id] = DraftStatus.Consumed;
        return true;
    }

    public static Optional<string> Parse(string content, ulong botId, bool replyToBot, bool replyPingEnabled)
    {
        string body = content
            .Replace($"<@{botId}>", string.Empty, StringComparison.Ordinal)
            .Replace($"<@!{botId}>", string.Empty, StringComparison.Ordinal);

        if (body.Length != content.Length)
            return body.Trim();

        return replyToBot && replyPingEnabled ? content : default(Optional<string>);
    }
}