namespace SylvanBot.Application.Features.Crabs;

/// <summary>A consistent snapshot of the four permanent boards.</summary>
/// <param name="Players">Up to 50 callers in record order.</param>
/// <param name="Seniority">The first 50 officers in current order of seniority.</param>
/// <param name="Command">The open tenure and its holder’s service across all terms.</param>
public sealed record CrabBoards(CrabBoards.Standing[] Players, RankedCrab[] Seniority, CrabBoards.Office Command)
{
    /// <summary>Orders personal bests before limiting the Expedition Register to 50 callers.</summary>
    /// <param name="players">One standing per caller in the same guild.</param>
    /// <returns>
    /// Records by count, Distinction, CP, lower position sum, earlier achievement, then unsigned user ID. Known values precede
    /// missing ones.
    /// </returns>
    /// <remarks>PostgreSQL stores snowflakes as signed bigints, so the unsigned upper half must sort last.</remarks>
    public static IQueryable<Standing> Register(IQueryable<Standing> players) =>
        Order(players)
            .Take(50);

    internal static IQueryable<Standing> Order(IQueryable<Standing> players) =>
        players
            .OrderByDescending(player => player.Count)
            .ThenBy(player => player.Distinction == null)
            .ThenByDescending(player => player.Distinction)
            .ThenByDescending(player => player.Cp)
            .ThenBy(player => player.Sum == null)
            .ThenBy(player => player.Sum)
            .ThenBy(player => player.Achieved == null)
            .ThenBy(player => player.Achieved)
            .ThenBy(player => (long)player.UserId < 0)
            .ThenBy(player => player.UserId);

    /// <summary>One caller’s durable best, including incomplete historical records.</summary>
    public sealed record Standing
    {
        /// <summary>Discord user ID, the final tie-breaker.</summary>
        public required ulong UserId { get; init; }

        /// <summary>Number of crabs in the best call.</summary>
        public required int Count { get; init; }

        /// <summary>Combined dispatch power, zero for a count-only legacy record.</summary>
        public int Cp { get; init; }

        /// <summary>Exact empirical score for expeditions with dispatch data.</summary>
        public int? Distinction { get; init; }

        /// <summary>Sum of dispatch positions, unknown for legacy records.</summary>
        public int? Sum { get; init; }

        /// <summary>Effective time of the best call, absent when the original time is unknown.</summary>
        public DateTimeOffset? Achieved { get; init; }
    }

    /// <summary>The holder and tenure displayed by the Office of the Admiral of the Fleet.</summary>
    /// <param name="Holder">Current officer with live name and attribution.</param>
    /// <param name="Sequence">Guild-wide appointment number, starting at one.</param>
    /// <param name="Appointed">UTC start of the open tenure.</param>
    /// <param name="Predecessor">Previous holder’s service number, absent on inauguration.</param>
    /// <param name="Time">Lifetime service including the open term.</param>
    /// <param name="Watch">The latest appointment, even after a name removal.</param>
    /// <param name="PreviousIdentity">Previous holder only while the name recorded on relief still applies.</param>
    public sealed record Office(
        Crab Holder,
        long Sequence,
        DateTimeOffset Appointed,
        Optional<int> Predecessor,
        CrabRecords.ServiceTime Time,
        Optional<Watch> Watch = default,
        Optional<Crab> PreviousIdentity = default);

    /// <summary>The live watch with the current rank and revision-safe naming credit.</summary>
    public sealed record Watch(RankedCrab Officer, DateTimeOffset Appointed);
}
