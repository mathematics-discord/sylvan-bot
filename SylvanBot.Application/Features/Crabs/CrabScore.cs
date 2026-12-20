namespace SylvanBot.Application.Features.Crabs;

/// <summary>One scored call or a historical count-only best.</summary>
/// <param name="Count">Number of officers who answered.</param>
/// <param name="Cp">Sum of dispatch power, zero for historical counts.</param>
/// <param name="PositionSum">Sum of dispatch positions, absent for historical counts.</param>
/// <param name="AchievedAtUtc">Effective call time, absent when unknown.</param>
public sealed record CrabScore(int Count, int Cp = 0, Optional<int> PositionSum = default, Optional<DateTimeOffset> AchievedAtUtc = default)
{
    private (int Count, int Cp, bool MissingSum, int Sum, bool MissingTime, DateTimeOffset Time) SortKey =>
        (-Count, -Cp, !PositionSum.HasValue, PositionSum.ValueOrDefault, !AchievedAtUtc.HasValue, AchievedAtUtc.ValueOrDefault);

    /// <summary>Compares count, power, lower position sum, then earlier achievement.</summary>
    /// <param name="other">Existing best, possibly missing historical tie-breakers.</param>
    /// <returns>True only for a strict improvement. A known tie-breaker precedes an unknown one.</returns>
    public bool Beats(CrabScore other) => SortKey.CompareTo(other.SortKey) < 0;
}