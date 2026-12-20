namespace SylvanBot.Application.Features.Crabs;

/// <summary>One scored call or a historical count-only best.</summary>
/// <param name="Count">Number of officers who answered.</param>
/// <param name="Cp">Sum of dispatch power, zero for historical counts.</param>
/// <param name="PositionSum">Sum of dispatch positions, absent for historical counts.</param>
/// <param name="AchievedAtUtc">Effective call time, absent when unknown.</param>
/// <param name="Distinction">Exact doubled sample count, absent for inspections and count-only scores.</param>
/// <param name="NavySize">Strength at dispatch, absent for count-only scores.</param>
/// <param name="ScoringVersion">Zero for count-only, one for the historical Navy, two under Order 02.</param>
public sealed record CrabScore(
    int Count,
    int Cp = 0,
    Optional<int> PositionSum = default,
    Optional<DateTimeOffset> AchievedAtUtc = default,
    Optional<int> Distinction = default,
    Optional<int> NavySize = default,
    int ScoringVersion = 0)
{
    private (int Count, bool MissingD, int D, int Cp, bool MissingSum, int Sum, bool MissingTime, DateTimeOffset Time) SortKey =>
        (-Count, !Distinction.HasValue, -Distinction.ValueOrDefault, -Cp,
            !PositionSum.HasValue, PositionSum.ValueOrDefault, !AchievedAtUtc.HasValue, AchievedAtUtc.ValueOrDefault);

    /// <summary>Compares count, exact Distinction, power, lower position sum, then earlier achievement.</summary>
    /// <param name="other">Existing best, possibly missing historical tie-breakers.</param>
    /// <returns>True only for a strict improvement. A known tie-breaker precedes an unknown one.</returns>
    public bool Beats(CrabScore other) => SortKey.CompareTo(other.SortKey) < 0;
}