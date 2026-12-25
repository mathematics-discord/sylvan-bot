namespace SylvanBot.Application.Features.Crabs;

/// <summary>Inclusive rank boundaries scaled once for a particular active strength.</summary>
public sealed class NavyRanks
{
    private readonly CrabRank[] _ranks = new CrabRank[11];

    /// <summary>Calculates the ten transitions from the permanent full-strength quotas.</summary>
    /// <param name="strength">Number of active officers.</param>
    public NavyRanks(int strength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(strength, Navy.MinimumStrength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(strength, Navy.Size);

        Strength = strength;
        double exponent = Math.Log(strength) / Math.Log(Navy.Size);

        for (int i = 0; i < _ranks.Length; i++)
        {
            CrabRank rank = CrabRank.ForGrade(10 - i);

            int last = rank.Grade switch
            {
                10 => 1,
                0 => strength,
                _ => (int)Math.Floor(Math.Pow(rank.LastPosition, exponent) + 0.5),
            };

            _ranks[i] = rank with { LastPosition = last };
        }
    }

    /// <summary>Number of ranked officers.</summary>
    public int Strength { get; }

    /// <summary>Resolves a one-based place in this active list.</summary>
    /// <param name="position">Place from one through the active strength.</param>
    /// <returns>The rank covering this position.</returns>
    public CrabRank ForPosition(int position)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(position, other: 1);

        foreach (CrabRank rank in _ranks)
            if (position <= rank.LastPosition)
                return rank;

        throw new ArgumentOutOfRangeException(nameof(position));
    }
}