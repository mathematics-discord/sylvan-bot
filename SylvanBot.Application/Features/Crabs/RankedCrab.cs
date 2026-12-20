namespace SylvanBot.Application.Features.Crabs;

public sealed record RankedCrab(Crab Crab, int Position)
{
    public CrabRank Rank => CrabRank.At(Position);
}
