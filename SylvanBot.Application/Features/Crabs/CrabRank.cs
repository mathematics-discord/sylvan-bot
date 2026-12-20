using System.Collections.Immutable;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>A contiguous grade in the Navy’s seniority table.</summary>
/// <param name="LastPosition">Last one-based position holding this grade.</param>
/// <param name="Grade">Numeric grade from zero through ten.</param>
/// <param name="Title">Display title of this rank.</param>
public sealed record CrabRank(int LastPosition, int Grade, string Title)
{
    private static readonly ImmutableArray<CrabRank> Ranks =
    [
        new CrabRank(LastPosition: 1, Grade: 10, "Admiral of the Fleet"),
        new CrabRank(LastPosition: 3, Grade: 9, "Admiral"),
        new CrabRank(LastPosition: 8, Grade: 8, "Vice Admiral"),
        new CrabRank(LastPosition: 20, Grade: 7, "Rear Admiral"),
        new CrabRank(LastPosition: 50, Grade: 6, "Commodore"),
        new CrabRank(LastPosition: 125, Grade: 5, "Captain"),
        new CrabRank(LastPosition: 250, Grade: 4, "Commander"),
        new CrabRank(LastPosition: 500, Grade: 3, "Lieutenant Commander"),
        new CrabRank(LastPosition: 1000, Grade: 2, "Lieutenant"),
        new CrabRank(LastPosition: 2000, Grade: 1, "Sub-Lieutenant"),
        new CrabRank(Navy.Size, Grade: 0, "Midshipman"),
    ];

    /// <summary>Crab power contributed by an officer holding this grade at dispatch.</summary>
    public int Cp => 1 << Grade;

    /// <summary>Application emoji key for a portrait at this grade.</summary>
    public string PortraitKey => $"crab_{Key}";

    /// <summary>Application emoji key for the corresponding sleeve insignia.</summary>
    public string SleeveKey => $"crab_lace_{Key}";

    private string Key => Grade == 0 ? "midshipman" : $"of{Grade}";

    /// <summary>Looks up a recorded grade without consulting today’s roster.</summary>
    /// <param name="grade">Numeric grade from zero through ten.</param>
    /// <returns>Rank represented by that grade.</returns>
    public static CrabRank ForGrade(int grade) => Ranks[10 - grade];

    /// <summary>Resolves seniority against the fixed rank quotas.</summary>
    /// <param name="position">One-based place in the Navy.</param>
    /// <returns>The rank covering this position.</returns>
    public static CrabRank ForPosition(int position)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(position, other: 1);

        foreach (CrabRank rank in Ranks)
            if (position <= rank.LastPosition)
                return rank;

        throw new ArgumentOutOfRangeException(nameof(position));
    }
}