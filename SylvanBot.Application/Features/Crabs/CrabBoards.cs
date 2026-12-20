namespace SylvanBot.Application.Features.Crabs;

public sealed record CrabBoards(CrabBoards.Standing[] Players, RankedCrab[] Seniority, CrabBoards.Office Command)
{
    // PostgreSQL stores snowflakes as signed bigints. Sort the unsigned upper half last.
    public static IQueryable<Standing> Register(IQueryable<Standing> players) =>
        players
            .OrderByDescending(player => player.Count)
            .ThenByDescending(player => player.Cp)
            .ThenBy(player => player.Sum == null)
            .ThenBy(player => player.Sum)
            .ThenBy(player => player.Achieved == null)
            .ThenBy(player => player.Achieved)
            .ThenBy(player => (long)player.UserId < 0)
            .ThenBy(player => player.UserId)
            .Take(50);

    public sealed record Standing
    {
        public required ulong UserId { get; init; }
        public required int Count { get; init; }
        public int Cp { get; init; }
        public int? Sum { get; init; }
        public DateTimeOffset? Achieved { get; init; }
    }

    public sealed record Office(
        Crab Holder,
        long Sequence,
        DateTimeOffset Appointed,
        Optional<int> Predecessor,
        CrabRecords.ServiceTime Time);
}
