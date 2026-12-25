using System.Text.RegularExpressions;

namespace SylvanBot.Features.EmojiYoink;

using static RegexOptions;

public static partial class CustomEmojiMentionParser
{
    [GeneratedRegex(@"<a?:[^<>\s:]+:[0-9]+>", Compiled, matchTimeoutMilliseconds: 500)]
    private static partial Regex MentionPattern { get; }

    public static Emote ParseStrict(string input)
    {
        string candidate = input.Trim();

        return ParseMention(candidate, EmojiYoinkErrors.InvalidCustomEmoji);
    }

    public static Emote ParseMessage(string content)
    {
        MatchCollection matches = MentionPattern.Matches(content);

        if (matches.Count != 1)
            throw EmojiYoinkErrors.InvalidMessageEmoji;

        return ParseMention(matches[0].Value, EmojiYoinkErrors.InvalidMessageEmoji);
    }

    private static Emote ParseMention(string candidate, EmojiImportException error)
    {
        if (
            !Emote.TryParse(candidate, out Emote emote)
            || emote.Id == 0
            || !string.Equals(candidate, emote.ToString(), StringComparison.Ordinal)
        )

            throw error;


        return emote;
    }
}