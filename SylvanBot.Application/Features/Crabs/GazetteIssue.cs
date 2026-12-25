using System.Text.Json.Serialization;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Identity, coverage, and copy choice of a single Gazette issue.</summary>
/// <param name="Number">One-based issue number within the guild.</param>
/// <param name="Published">Reserved masthead date, retained across repairs.</param>
/// <param name="From">First reporting day, retained for the legacy masthead.</param>
/// <param name="Through">Last reporting day included.</param>
/// <param name="Copy">Stable index into the issue’s citation variants.</param>
/// <param name="StartUtc">Inclusive start, absent on daily issues.</param>
/// <param name="EndUtc">Exclusive press deadline, absent on daily issues.</param>
public sealed record GazetteIssue(
    int Number,
    DateOnly Published,
    DateOnly From,
    DateOnly Through,
    int Copy,
    DateTimeOffset? StartUtc = null,
    DateTimeOffset? EndUtc = null)
{
    /// <summary>Gets the edition for the original deadline, independent of delivery time.</summary>
    [JsonIgnore]
    public string Edition => EndUtc switch
    {
        null => "Daily Edition",
        _ when Number == 1 => "First Issue",
        { UtcDateTime.Hour: 8 } => "Morning Edition",
        _ => "Evening Edition",
    };

    /// <summary>Determines which reporting day contains an event.</summary>
    /// <param name="instant">Effective event time, in any offset.</param>
    /// <returns>Calendar date in UTC.</returns>
    public static DateOnly Day(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);

    /// <summary>Locates the inclusive beginning of a reporting day.</summary>
    /// <param name="day">UTC calendar date.</param>
    /// <returns>Midnight at offset zero.</returns>
    public static DateTimeOffset Midnight(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    /// <summary>Finds the last stroke of eight, including an exact match.</summary>
    /// <param name="now">Observation instant in any offset.</param>
    /// <returns>08:00 or 20:00 UTC, never in the future.</returns>
    public static DateTimeOffset Deadline(DateTimeOffset now)
    {
        int hour = now.UtcDateTime.Hour;
        return Midnight(Day(now)).AddHours(hour switch { < 8 => -4, < 20 => 8, _ => 20 });
    }

    /// <summary>Founds the newspaper at press time, then combines all elapsed deadlines into one issue.</summary>
    /// <param name="now">UTC press time, sampled under the game writer.</param>
    /// <param name="commissioned">Start of the inaugural appointment.</param>
    /// <param name="current">Most recently published issue, absent before the first press.</param>
    /// <returns>The next issue, absent if no further interval is complete.</returns>
    public static Optional<GazetteIssue> Due(DateTimeOffset now, DateTimeOffset commissioned, GazetteIssue? current)
    {
        if (current is { EndUtc: null })
            throw new InvalidOperationException("A daily Gazette has already been published. Reconcile its number before founding the newspaper.");

        DateTimeOffset start = (current?.EndUtc ?? commissioned).ToUniversalTime();
        DateTimeOffset end = current is null ? now.ToUniversalTime() : Deadline(now);

        if (end <= start)
            return default;

        int number = checked((current?.Number ?? 0) + 1);
        DateOnly from = Day(start);
        return new GazetteIssue(number, Day(now), from, Day(end.AddTicks(-1)), (number + from.DayNumber) % 3, start, end);
    }
}