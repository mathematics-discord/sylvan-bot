namespace SylvanBot.Application.Features.Crabs;

public sealed record Dispatch(ulong SummonerId, CrabScore Score, RecordChange Record, CrabScore PersonalBest, RankedCrab[] Reunions)
{
    public bool IsRare => Score.Count > 67;
}
