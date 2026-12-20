namespace SylvanBot.Application.Features.Crabs;

/// <summary>Pairs an officer with their standing in one snapshot of the Navy.</summary>
/// <param name="Crab">Officer as recorded in this snapshot.</param>
/// <param name="Position">One-based place in seniority order. First place holds supreme command.</param>
public sealed record RankedCrab(Crab Crab, int Position)
{
    /// <summary>Rank attached to this position when the snapshot was taken.</summary>
    public CrabRank Rank => CrabRank.ForPosition(Position);
}