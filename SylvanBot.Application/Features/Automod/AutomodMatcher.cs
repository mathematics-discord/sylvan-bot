using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace SylvanBot.Application.Features.Automod;

public sealed class AutomodMatcher
{
    private readonly ImmutableArray<(AutomodRule Rule, Regex Regex)> _rules;

    public AutomodMatcher(IEnumerable<AutomodRule> rules)
    {
        _rules = rules
            .Select(rule =>
            {
                AutomodRule copy = new AutomodRule
                {
                    Id = rule.Id,
                    GuildId = rule.GuildId,
                    Pattern = rule.Pattern,
                    MatchType = rule.MatchType,
                    Action = rule.Action,
                    DurationSeconds = rule.DurationSeconds,
                };

                try
                {
                    return (copy, CreateRegex(copy.Pattern, copy.MatchType));
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException or RegexMatchTimeoutException)
                {
                    throw new FormatException($"Invalid automod rule {rule.Id} in guild {rule.GuildId}.", ex);
                }
            })
            .ToImmutableArray();
    }

    public AutomodMatchResult Match(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Optional<AutomodRule> selected = default;
        (int Priority, int Position, long RuleId) selectedKey = default;
        int matchLength = 0;
        ImmutableArray<long>.Builder timedOutRuleIds = ImmutableArray.CreateBuilder<long>();

        foreach ((AutomodRule rule, Regex regex) in _rules)
        {
            Match match;

            try
            {
                match = regex.Match(text);
            }
            catch (RegexMatchTimeoutException)
            {
                timedOutRuleIds.Add(rule.Id);

                continue;
            }

            if (!match.Success)
                continue;

            (int Priority, int Position, long RuleId) key = (Priority(rule.Action), match.Index, rule.Id);

            if (selected.HasValue && key.CompareTo(selectedKey) >= 0)
                continue;

            selected = rule;
            selectedKey = key;
            matchLength = match.Length;
        }

        Optional<AutomodMatch> winner = selected.HasValue
            ? new AutomodMatch(selected.Value, FormatReason(text, selected.Value.Id, selectedKey.Position, matchLength))
            : default(Optional<AutomodMatch>);

        return new AutomodMatchResult(winner, timedOutRuleIds.ToImmutable());

        static int Priority(AutomodAction action)
        {
            return action switch
            {
                AutomodAction.Ban => 1,
                AutomodAction.Mute => 2,
                AutomodAction.Delete => 3,
                AutomodAction.Note => 4,
                _ => int.MaxValue,
            };
        }
    }

    internal static Regex CreateRegex(string pattern, AutomodMatchType matchType)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            throw new FormatException("Automod patterns cannot be empty.");

        string expression = matchType switch
        {
            AutomodMatchType.Word => @"\b" + Regex.Escape(pattern) + @"\b",
            AutomodMatchType.Regex => pattern,
            _ => throw new ArgumentOutOfRangeException(nameof(matchType)),
        };

        Regex regex = new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        if (regex.IsMatch(string.Empty))
            throw new FormatException("Automod patterns must not match empty text.");

        return regex;
    }

    private static string FormatReason(string text, long ruleId, int position, int length)
    {
        const int contextLimit = 390;
        string context = text;

        if (text.Length > contextLimit)
        {
            const int retainedLength = contextLimit - 6;
            int start = Math.Clamp(position - (Math.Max(val1: 0, retainedLength - length) / 2), min: 0, text.Length - retainedLength);
            int end = start + retainedLength;
            context = (start > 0 ? "..." : string.Empty) + text[start..end] + (end < text.Length ? "..." : string.Empty);
        }

        context = string.Join(" ", context.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string delimiter = "`";

        if (context.Contains('`'))
        {
            delimiter = "``";
            context = context.Replace("`", "`\u200D", StringComparison.Ordinal);

            if (context.Length > contextLimit)
                context = context[..(contextLimit - 3)] + "...";

            context = " " + context + " ";
        }

        return $"Automatic action: message matches pattern {ruleId}\n{delimiter}{context}{delimiter}";
    }
}