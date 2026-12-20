namespace SylvanBot.Application.Features.Crabs;

public sealed record GazetteIssue(int Number, DateOnly Published, DateOnly From, DateOnly Through, int Copy)
{
    public static DateOnly Day(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);

    public static DateTimeOffset Midnight(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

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
