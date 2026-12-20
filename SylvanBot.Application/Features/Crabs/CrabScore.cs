namespace SylvanBot.Application.Features.Crabs;

// Count alone represents a legacy best. Known sums and times sort ahead of missing ones.
public sealed record CrabScore(int Count, int Cp = 0, Optional<int> PositionSum = default, Optional<DateTimeOffset> AchievedAtUtc = default)
{
    private (int Count, int Cp, bool MissingSum, int Sum, bool MissingTime, DateTimeOffset Time) SortKey =>
        (-Count, -Cp, !PositionSum.HasValue, PositionSum.ValueOrDefault, !AchievedAtUtc.HasValue, AchievedAtUtc.ValueOrDefault);

    public bool Beats(CrabScore other) => SortKey.CompareTo(other.SortKey) < 0;
}
