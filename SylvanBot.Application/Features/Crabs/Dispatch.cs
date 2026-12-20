namespace SylvanBot.Application.Features.Crabs;

/// <summary>Score and caller-facing facts frozen before expedition credit.</summary>
/// <param name="SummonerId">Member who called the Navy.</param>
/// <param name="Score">Count, CP, position sum, and effective time of this draw.</param>
/// <param name="Record">How this score affected the caller’s record.</param>
/// <param name="PersonalBest">Best score after comparing the draw.</param>
/// <param name="Reunions">Participating officers named by this caller, in dispatch order.</param>
public sealed record Dispatch(ulong SummonerId, CrabScore Score, RecordChange Record, CrabScore PersonalBest, RankedCrab[] Reunions)
{
    /// <summary>True when the draw continues past the first 67 officers.</summary>
    public bool IsRare => Score.Count > 67;
}