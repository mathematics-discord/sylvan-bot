namespace SylvanBot.Application.Features.Crabs;

/// <summary>Scores dispatch power and seniority against 100,000 reproducible reference crews.</summary>
public static class Distinction
{
    /// <summary>Measures a saved or newly drawn expedition using its original eligibility rules.</summary>
    /// <param name="version">One for the historical Navy or two for Order 02.</param>
    /// <param name="strength">Active strength at dispatch, before excluding any positions.</param>
    /// <param name="count">Number of respondents, at least two.</param>
    /// <param name="cp">Total dispatch power.</param>
    /// <param name="positionSum">Sum of one-based dispatch positions.</param>
    /// <param name="ct">Cancels sampling without retaining any partial results.</param>
    /// <returns>Twice the number of weaker samples plus the number of exact ties.</returns>
    public static int Calculate(int version, int strength, int count, int cp, int positionSum, CancellationToken ct = default) =>
        Calculate(version, new NavyRanks(strength), count, cp, positionSum, ct);

    internal static int Calculate(int version, NavyRanks ranks, int count, int cp, int positionSum, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, other: 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, ranks.Strength);

        var first = version switch
        {
            1 when ranks.Strength == Navy.Size => count < 41 ? 2 : 1,
            2 => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(version)),
        };

        var population = ranks.Strength - first + 1;
        var draws = Math.Min(count, population - count);

        if (draws == 0)
            return 100_000;

        Force[] pool = new Force[population];
        Force total = default;

        for (var i = 0; i < population; i++)
        {
            var position = first + i;
            pool[i] = new Force(ranks.ForPosition(position).Cp, position);
            total += pool[i];
        }

        // The state and the partially shuffled permutation both continue across samples.
        SplitMix64 random = new SplitMix64(ranks.Strength, count);
        Force target = new Force(cp, positionSum);
        var score = 0;

        for (var sample = 0; sample < 100_000; sample++)
        {
            if (sample % 256 == 0)
                ct.ThrowIfCancellationRequested();

            Force selected = Sample(pool, draws, ref random);
            Force crew = draws == count ? selected : total - selected;
            score += crew.CompareWith(target);
        }

        return score;
    }

    private static Force Sample(Force[] pool, int draws, ref SplitMix64 random)
    {
        Force sum = default;

        for (var i = 0; i < draws; i++)
        {
            var selected = i + random.Below(pool.Length - i);
            (pool[i], pool[selected]) = (pool[selected], pool[i]);
            sum += pool[i];
        }

        return sum;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Force(int Cp, int Positions)
    {
        public static Force operator +(Force x, Force y) => new Force(x.Cp + y.Cp, x.Positions + y.Positions);

        public static Force operator -(Force x, Force y) => new Force(x.Cp - y.Cp, x.Positions - y.Positions);

        internal int CompareWith(Force target)
        {
            if (Cp != target.Cp)
                return Cp < target.Cp ? 2 : 0;

            if (Positions == target.Positions)
                return 1;

            return Positions > target.Positions ? 2 : 0;
        }
    }

    // Order 02 fixes the exact stream for each (strength, count), independent of live randomness.
    private struct SplitMix64(int strength, int count)
    {
        private ulong _state = 0x4352414200000000UL | ((ulong)strength << 16) | (uint)count;

        internal int Below(int bound)
        {
            var range = (ulong)bound;
            var threshold = unchecked(0UL - range) % range;
            ulong word;

            do
                word = NextWord();
            while (word < threshold);

            return (int)(word % range);
        }

        private ulong NextWord()
        {
            unchecked
            {
                var z = _state += 0x9E3779B97F4A7C15UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }
    }
}