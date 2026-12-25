using static SylvanBot.Application.Features.Crabs.NavyResult;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>The inputs to one draw, sampled before any credit.</summary>
/// <param name="SummonerId">Member requesting the call.</param>
/// <param name="NowUtc">Effective instant used for cooldown, records, and credit.</param>
/// <param name="LastAcceptedUtc">Previous accepted call, absent for a new caller.</param>
/// <param name="PersonalBest">Previous best, absent before the first accepted call.</param>
/// <param name="InteractionId">Call responsible for any inspection reservation.</param>
public sealed record NavyCall(
    ulong SummonerId,
    DateTimeOffset NowUtc,
    Optional<DateTimeOffset> LastAcceptedUtc = default,
    Optional<CrabScore> PersonalBest = default,
    ulong InteractionId = 0)
{
    /// <summary>Applies the 390-second interval from the last accepted call.</summary>
    /// <returns>The original retry deadline while cooling down, otherwise no refusal.</returns>
    public Optional<Cooldown> CheckCooldown()
    {
        if (!LastAcceptedUtc.TryGet(out DateTimeOffset last))
            return default;

        DateTimeOffset deadline = last.ToUniversalTime().AddSeconds(390);

        if (NowUtc < deadline)
            return new Cooldown(deadline);

        return default;
    }

    internal Dispatch Score(RankedCrab[] crew, NavyRanks ranks, CancellationToken ct)
    {
        int cp = crew
            .Sum(member => member.Rank.Cp);

        int positions = crew
            .Sum(member => member.Position);

        Optional<int> distinction = crew.Length == 1
            ? default
            : new Optional<int>(Distinction.Calculate(version: 2, ranks, crew.Length, cp, positions, ct));

        CrabScore score = new CrabScore(crew.Length, cp, positions, NowUtc.ToUniversalTime(), distinction, ranks.Strength, ScoringVersion: 2);

        RankedCrab[] reunions = crew
            .Where(member => member.Crab.NamedBy.TryGet(out ulong userId) && userId == SummonerId)
            .ToArray();

        if (!PersonalBest.TryGet(out CrabScore? best))
            return new Dispatch(SummonerId, score, RecordChange.Baseline, score, reunions);

        return score.Beats(best)
            ? new Dispatch(SummonerId, score, RecordChange.Improved, score, reunions)
            : new Dispatch(SummonerId, score, RecordChange.Unchanged, best, reunions);
    }
}