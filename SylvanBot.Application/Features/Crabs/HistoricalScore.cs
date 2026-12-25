namespace SylvanBot.Application.Features.Crabs;

// Only valid historical records are promoted to version one. Never infer missing dispatch facts.
internal static class HistoricalScore
{
    // Prefix totals bound the power of any remaining selection, even on corrupt near-ocean scores.
    private static readonly int[] Power = CumulativePower();

    internal static void Convert(CrabPlayer player, bool commissioned, CancellationToken ct)
    {
        int count = player.PersonalBest;

        if (count is < 1 or > Navy.Size || AlreadyScored(player))
            throw new InvalidDataException("Invalid pre-Act player record.");

        if (player is { BestCp: 0, BestPositionSum: null, BestAchievedAtUtc: null })
            return;

        if (!commissioned
            || !player.BestAchievedAtUtc.HasValue
            || player.BestAchievedAtUtc > player.LastInvokedAt
            || player.BestPositionSum is not { } sum
            || !InBounds(count, player.BestCp, sum))
            throw new InvalidDataException("Incomplete or invalid historical dispatch.");

        player.BestScoringVersion = 1;
        player.BestNavySize = Navy.Size;

        if (count > 1)
            player.BestDistinction = Distinction.Calculate(1, Navy.Size, count, player.BestCp, sum, ct);
    }

    private static int[] CumulativePower()
    {
        int[] totals = new int[Navy.Size + 1];
        int position = 1;

        for (int grade = 10; grade >= 0; grade--)
        {
            CrabRank rank = CrabRank.ForGrade(grade);

            for (; position <= rank.LastPosition; position++)
                totals[position] = totals[position - 1] + rank.Cp;
        }

        return totals;
    }

    private static bool AlreadyScored(CrabPlayer player) =>
        player.BestScoringVersion != 0 || player.BestDistinction.HasValue || player.BestNavySize.HasValue;

    // For a fixed number drawn from one grade, all sums between its first and last
    // possible selections are attainable. Combine those intervals across grades. Checking
    // CP and position bounds separately would accept impossible pairs, e.g. 3 CP at 2 + 3.
    private static bool InBounds(int count, int cp, int sum)
    {
        int first = count < 41 ? 2 : 1;
        int grade = count < 41 ? 9 : 10;

        if (sum < FirstSum(first, count) || sum > LastSum(Navy.Size, count))
            return false;

        return CanMake(grade, first, count, cp, sum, sum);
    }

    private static bool CanMake(int grade, int first, int count, int cp, int low, int high)
    {
        if (count == 0 || grade == 0)
            return FitsMidshipmen(first, count, cp, low, high);

        if (count > Navy.Size - first + 1
            || cp < Power[Navy.Size] - Power[Navy.Size - count]
            || cp > Power[first + count - 1] - Power[first - 1])
            return false;

        if (low > LastSum(Navy.Size, count) || high < FirstSum(first, count))
            return false;

        CrabRank rank = CrabRank.ForGrade(grade);
        int limit = Math.Min(count, rank.LastPosition - first + 1);

        for (int take = limit; take >= 0; take--)
        {
            int remainingPower = cp - (take * rank.Cp);
            int minimum = low - LastSum(rank.LastPosition, take);
            int maximum = high - FirstSum(first, take);

            if (CanMake(grade - 1, rank.LastPosition + 1, count - take, remainingPower, minimum, maximum))
                return true;
        }

        return false;
    }

    private static bool FitsMidshipmen(int first, int count, int cp, int low, int high) =>
        count == cp && count <= Navy.Size - first + 1 && low <= LastSum(Navy.Size, count) && high >= FirstSum(first, count);

    private static int FirstSum(int first, int count) => count * ((2 * first) + count - 1) / 2;

    private static int LastSum(int last, int count) => count * ((2 * last) - count + 1) / 2;
}