using static SylvanBot.Application.Features.Crabs.NavyResult;

namespace SylvanBot.Application.Features.Crabs;

public sealed record NavyCall(
    ulong SummonerId,
    DateTimeOffset NowUtc,
    Optional<DateTimeOffset> LastAcceptedUtc = default,
    Optional<CrabScore> PersonalBest = default)
{
    public Optional<Cooldown> CheckCooldown()
    {
        if (!LastAcceptedUtc.TryGet(out DateTimeOffset last))
            return default;

        DateTimeOffset deadline = last.ToUniversalTime().AddSeconds(390);
        if (NowUtc < deadline)
            return new Cooldown(deadline);

        return default;
    }

    internal Dispatch Score(RankedCrab[] crew)
    {
        var cp = crew
            .Sum(member => member.Rank.Cp);
        var positions = crew
            .Sum(member => member.Position);
        CrabScore score = new CrabScore(crew.Length, cp, positions, NowUtc.ToUniversalTime());
        RankedCrab[] reunions = crew
            .Where(member => member.Crab.NamedBy.TryGet(out var userId) && userId == SummonerId)
            .ToArray();

        if (!PersonalBest.TryGet(out CrabScore? best))
            return new Dispatch(SummonerId, score, RecordChange.Baseline, score, reunions);

        return score.Beats(best)
            ? new Dispatch(SummonerId, score, RecordChange.Improved, score, reunions)
            : new Dispatch(SummonerId, score, RecordChange.Unchanged, best, reunions);
    }
}
