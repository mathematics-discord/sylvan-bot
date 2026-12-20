namespace SylvanBot.Application.Features.Crabs;

/// <summary>Identity, coverage, and copy choice of a single Gazette issue.</summary>
/// <param name="Number">One-based issue number within the guild.</param>
/// <param name="Published">Reserved masthead date, retained across repairs.</param>
/// <param name="From">First reporting day included.</param>
/// <param name="Through">Last reporting day included.</param>
/// <param name="Copy">Stable index into the issue’s citation variants.</param>
public sealed record GazetteIssue(int Number, DateOnly Published, DateOnly From, DateOnly Through, int Copy)
{
    /// <summary>Determines which reporting day contains an event.</summary>
    /// <param name="instant">Effective event time, in any offset.</param>
    /// <returns>Calendar date in UTC.</returns>
    public static DateOnly Day(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);

    /// <summary>Locates the inclusive beginning of a reporting day.</summary>
    /// <param name="day">UTC calendar date.</param>
    /// <returns>Midnight at offset zero.</returns>
    public static DateTimeOffset Midnight(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    /// <summary>Groups closed days whose noon publication deadline has arrived.</summary>
    /// <param name="now">UTC observation time.</param>
    /// <param name="firstDay">Commissioning date.</param>
    /// <param name="closedThrough">Most recently closed reporting date.</param>
    /// <param name="current">Last confirmed issue, absent before first publication.</param>
    /// <returns>The next issue using the first unused number, or no issue if caught up.</returns>
    public static Optional<GazetteIssue> Due(DateTimeOffset now, DateOnly firstDay, DateOnly closedThrough, GazetteIssue? current)
    {
        DateOnly today = Day(now);
        DateOnly lastDue = today.AddDays(now.UtcDateTime.Hour >= 12 ? -1 : -2);
        DateOnly from = current?.Through.AddDays(1) ?? firstDay;
        DateOnly through = lastDue < closedThrough ? lastDue : closedThrough;

        if (from > through)
            return default;

        var number = checked((current?.Number ?? 0) + 1);
        return new GazetteIssue(number, today, from, through, (number + from.DayNumber) % 3);
    }
}