using System.Collections.Immutable;

namespace SylvanBot.Application.Features.Crabs;

public sealed record CrabRank(int LastPosition, int Grade, string Title)
{
    private static readonly ImmutableArray<CrabRank> Ranks =
    [
        new CrabRank(1, 10, "Admiral of the Fleet"),
        new CrabRank(3, 9, "Admiral"),
        new CrabRank(8, 8, "Vice Admiral"),
        new CrabRank(20, 7, "Rear Admiral"),
        new CrabRank(50, 6, "Commodore"),
        new CrabRank(125, 5, "Captain"),
        new CrabRank(250, 4, "Commander"),
        new CrabRank(500, 3, "Lieutenant Commander"),
        new CrabRank(1000, 2, "Lieutenant"),
        new CrabRank(2000, 1, "Sub-Lieutenant"),
        new CrabRank(Navy.Size, 0, "Midshipman"),
    ];

    public int Cp => 1 << Grade;
    public string PortraitKey => $"crab_{Key}";
    public string SleeveKey => $"crab_lace_{Key}";

    private string Key => Grade == 0 ? "midshipman" : $"of{Grade}";

    public static CrabRank At(int position)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(position, 1);

        foreach (CrabRank rank in Ranks)
            if (position <= rank.LastPosition)
                return rank;

        throw new ArgumentOutOfRangeException(nameof(position));
    }
}
