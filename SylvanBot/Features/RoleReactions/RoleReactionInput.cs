using System.Globalization;

namespace SylvanBot.Features.RoleReactions;

internal static class RoleReactionInput
{
    public static string GetEmojiKey(IEmote emote)
    {
        if (emote is Emote custom)
            return "custom:" + custom.Id.ToString(CultureInfo.InvariantCulture);

        string unicode = emote.Name.Replace("\uFE0E", string.Empty, StringComparison.Ordinal)
            .Replace("\uFE0F", string.Empty, StringComparison.Ordinal);

        return "unicode:" + unicode;
    }

    public static DotNext.Optional<IEmote> ParseEmoji(string text)
    {
        string input = text.Trim();

        if (input.Length is 0 or > 128)
            return default;

        if (Emote.TryParse(input, out Emote custom))
        {
            bool validCustomEmoji = custom.Id != 0 && string.Equals(input, custom.ToString(), StringComparison.Ordinal);

            return validCustomEmoji ? new DotNext.Optional<IEmote>(custom) : default;
        }

        if (StringInfo.ParseCombiningCharacters(input).Length != 1)
            return default;

        return Emoji.TryParse(input, out Emoji unicode) ? new DotNext.Optional<IEmote>(unicode) : default;
    }

    public static DotNext.Optional<MessageLink> ParseMessageLink(string text, ulong guildId)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri? uri))
            return default;

        bool discordHost = uri.Host is "discord.com" or "canary.discord.com" or "ptb.discord.com";

        bool supportedAddress =
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            && discordHost
            && uri.IsDefaultPort
            && uri.UserInfo.Length == 0;

        if (!supportedAddress)
            return default;

        string[] parts = uri.AbsolutePath.TrimEnd('/').Split('/');

        if (parts.Length != 5 || !string.Equals(parts[1], "channels", StringComparison.Ordinal))
            return default;

        if (!ulong.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out ulong linkedGuildId))
            return default;

        if (!ulong.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out ulong channelId))
            return default;

        if (!ulong.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out ulong messageId))
            return default;

        if (linkedGuildId != guildId || channelId == 0 || messageId == 0)
            return default;

        return new DotNext.Optional<MessageLink>(new MessageLink(channelId, messageId));
    }

    public sealed record MessageLink(ulong ChannelId, ulong MessageId);
}