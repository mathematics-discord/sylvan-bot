using System.Globalization;
using System.Text.RegularExpressions;

namespace SylvanBot.Application.Features.Tickets;

public sealed partial record TicketDetails
{
    public TicketDetails(TicketDurationEdit duration, string? comment)
    {
        if (duration.Value is null)
            throw new BotCommandException("A duration edit choice is required.");

        Duration = duration;
        Comment = comment;
    }

    public TicketDurationEdit Duration { get; init; }
    public string? Comment { get; private init; }
    public bool HasDuration => Duration.Value is TicketDurationEdit.Set or TicketDurationEdit.Permanent;

    public long? DurationSeconds => Duration.Value switch
    {
        TicketDurationEdit.Set { Seconds: > 0 } duration => duration.Seconds,
        TicketDurationEdit.Permanent => null,
        _ => throw new BotCommandException("A positive duration is required."),
    };

    [GeneratedRegex(
        @"\G\s*(?<amount>[+-]?[0-9]+)\s*(?<unit>seconds?|secs?|s|minutes?|mins?|m|hours?|hrs?|h|days?|d|weeks?|w|months?|years?|y)(?![\p{L}])[\s,;:]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 100)]
    private static partial Regex DurationItem { get; }

    [GeneratedRegex(@"\A\s*(?:permanent|perm|p)\b[\s,;:]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Permanent { get; }

    public static TicketDetails ParseReply(string text)
    {
        if (text.Length > Ticket.CommentLimit + 200)
            throw new BotCommandException("The reply is too long. Nothing was changed.");

        Match permanent = Permanent.Match(text);

        if (permanent.Success)
            return new TicketDetails(new TicketDurationEdit.Permanent(), ReadComment(text[permanent.Length..]));

        var offset = 0;
        long seconds = 0;

        try
        {
            while (true)
            {
                Match match = DurationItem.Match(text, offset);

                if (!match.Success)
                    break;

                var amount = long.Parse(match.Groups["amount"].Value, CultureInfo.InvariantCulture);

                if (amount <= 0)
                    throw new BotCommandException("Duration items must be positive. Nothing was changed.");

                var unit = match.Groups["unit"].Value;

                var multiplier = string.Equals(unit, "M", StringComparison.Ordinal)
                    ? 2592000
                    : unit.ToLowerInvariant() switch
                    {
                        "s" or "sec" or "secs" or "second" or "seconds" => 1,
                        "m" or "min" or "mins" or "minute" or "minutes" => 60,
                        "h" or "hr" or "hrs" or "hour" or "hours" => 3600,
                        "d" or "day" or "days" => 86400,
                        "w" or "week" or "weeks" => 604800,
                        "month" or "months" => 2592000,
                        "y" or "year" or "years" => 31536000,
                        _ => throw new BotCommandException("Unknown duration unit. Nothing was changed."),
                    };

                seconds = checked(seconds + checked(amount * multiplier));
                offset = match.Index + match.Length;
            }
        }
        catch (OverflowException exception)
        {
            throw new BotCommandException("That duration is too large. Nothing was changed.", exception);
        }

        var remainder = text[offset..].Trim();
        var startsWithNumber = remainder.Length > 0 && (char.IsDigit(remainder[0]) || remainder[0] is '+' or '-');

        if (startsWithNumber)
            throw new BotCommandException("Use a duration such as '1 day 8 hours, breaking rules'. Nothing was changed.");

        var comment = ReadComment(remainder);

        if (offset == 0 && comment is null)
            throw new BotCommandException("Supply a duration or a nonblank comment. Nothing was changed.");

        return new TicketDetails(offset > 0 ? new TicketDurationEdit.Set(seconds) : new TicketDurationEdit.Keep(), comment);
    }

    public static TicketDetails ParseFields(string? duration, string? comment)
    {
        if (duration is null)

            return new TicketDetails(
                new TicketDurationEdit.Keep(),
                comment is null ? null : RequireComment(comment));

        TicketDetails details = ParseReply(duration);

        if (!details.HasDuration || details.Comment is not null)
            throw new BotCommandException("The duration field must contain only a duration or 'permanent'. Nothing was changed.");

        return details with { Comment = comment is null ? null : RequireComment(comment) };
    }

    public bool ChangesStoredDuration(long? currentSeconds) => HasDuration && DurationSeconds != currentSeconds;

    public DateTimeOffset? Expiry(DateTimeOffset actionTime)
    {
        if (DurationSeconds is not { } seconds)
            return null;

        try
        {
            return actionTime.AddSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new BotCommandException("That duration is too large. Nothing was changed.", exception);
        }
    }

    public DateTimeOffset TimeoutExpiry(DateTimeOffset actionTime) =>
        Expiry(actionTime) ?? throw new BotCommandException("Discord timeouts cannot be permanent. Nothing was changed.");

    private static string? ReadComment(string text) => string.IsNullOrWhiteSpace(text)
        ? null
        : RequireComment(text);

    private static string RequireComment(string text)
    {
        var comment = text.Trim();

        return comment.Length is 0 or > Ticket.CommentLimit
            ? throw new BotCommandException($"Comments must contain 1 to {Ticket.CommentLimit:N0} characters. Nothing was changed.")
            : comment;
    }
}