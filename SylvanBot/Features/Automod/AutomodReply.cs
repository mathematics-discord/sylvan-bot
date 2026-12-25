using System.Globalization;
using SylvanBot.Application.Features.Automod;

namespace SylvanBot.Features.Automod;

internal static class AutomodReply
{
    public static (string Text, bool AttachPattern) FormatRule(AutomodRule rule)
    {
        string status = rule.Disabled ? "Disabled" : "Active";
        string action = AutomodRuleList.DescribeAction(rule);
        string details = string.Create(CultureInfo.InvariantCulture, $"**Automod rule #{rule.Id}**\n{status} | {rule.MatchType} | {action}");
        const string opening = "\n```\n";
        const string closing = "\n```";

        bool hasControlCharacters = rule.Pattern
            .Any(character => character != '\n' && char.IsControl(character));

        bool attachPattern = rule.Pattern.Length > 2000 - details.Length - opening.Length - closing.Length
            || rule.Pattern.Contains("```", StringComparison.Ordinal)
            || hasControlCharacters;

        return attachPattern
            ? (details + "\nThe full pattern is attached.", true)
            : (details + opening + rule.Pattern + closing, false);
    }

    public static string WithRefreshStatus(string response, bool refreshed) =>
        refreshed
            ? response
            : response
            + " Database operation completed, but runtime refresh failed; the previous configuration remains active. Retry a management change or restart the bot.";

    public static async Task SendAsync(IDiscordInteraction interaction, string text, bool ephemeral = true)
    {
        // Keep user content literal, encoding backticks so they cannot close a code block.
        string safeText = text.Replace("`", "\\u0060", StringComparison.Ordinal);
        string[] chunks = MessageChunker.SplitMessageIntoChunks(safeText, chunkSize: 1980);
        bool first = true;

        foreach (string chunk in chunks)
        {
            string content = "```\n" + chunk + "\n```";

            if (first)
            {
                await interaction.ModifyOriginalResponseAsync(properties =>
                {
                    properties.Content = content;
                    properties.AllowedMentions = AllowedMentions.None;
                });

                first = false;
            }
            else
                await interaction.FollowupAsync(content, ephemeral: ephemeral, allowedMentions: AllowedMentions.None);
        }
    }
}