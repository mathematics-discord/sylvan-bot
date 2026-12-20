namespace SylvanBot.Application.Features.Crabs;

/// <summary>Pairs an officer with their standing in one snapshot of the Navy.</summary>
/// <param name="Crab">Officer as recorded in this snapshot.</param>
/// <param name="Position">One-based place in seniority order. First place holds supreme command.</param>
/// <param name="Rank">Rank resolved at this snapshot's active strength.</param>
public sealed record RankedCrab(Crab Crab, int Position, CrabRank Rank);