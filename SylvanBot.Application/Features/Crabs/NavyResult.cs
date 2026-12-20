namespace SylvanBot.Application.Features.Crabs;

/// <summary>Result of applying the call rules to a snapshot, before persistence.</summary>
public union NavyResult(NavyResult.Inspection, NavyResult.Expedition, NavyResult.Cooldown)
{
    /// <summary>The caller is still within the previous draw’s cooldown.</summary>
    /// <param name="RetryAtUtc">First UTC instant when another draw is allowed.</param>
    public sealed record Cooldown(DateTimeOffset RetryAtUtc);

    /// <summary>One officer answers without expedition credit or reranking.</summary>
    /// <param name="Dispatch">Score and record comparison at inspection.</param>
    /// <param name="Officer">Officer as seen by the caller.</param>
    /// <param name="Change">Inspection and first-sighting changes.</param>
    /// <param name="Navy">Snapshot after the inspection.</param>
    /// <param name="Offered">Whether this inspection reserved the officer for naming.</param>
    public sealed record Inspection(Dispatch Dispatch, RankedCrab Officer, CrabChange Change, Navy Navy, bool Offered)
    {
        /// <summary>The officer only when this call reserved naming rights.</summary>
        public Optional<RankedCrab> NamingCandidate => Offered ? new Optional<RankedCrab>(Officer) : default;
    }

    /// <summary>A scored expedition and its resulting service changes, before persistence.</summary>
    /// <param name="Dispatch">Score, record outcome, and reunions before credit.</param>
    /// <param name="Formation">Category determined by crew size.</param>
    /// <param name="Commander">Most senior participant before credit.</param>
    /// <param name="Manifest">All participants in dispatch display order.</param>
    /// <param name="Changes">Every changed service record, including career highs for absentees.</param>
    /// <param name="DailyRegister">All named ordinary promotions, including returns to earlier grades.</param>
    /// <param name="Honours">Succession followed by named new highs from OF-3 through OF-9.</param>
    /// <param name="Navy">Reranked roster after all credits and career highs.</param>
    public sealed record Expedition(
        Dispatch Dispatch,
        Formation Formation,
        RankedCrab Commander,
        RankedCrab[] Manifest,
        CrabChange[] Changes,
        Promotion[] DailyRegister,
        Honour[] Honours,
        Navy Navy)
    {
        /// <summary>True if the incumbent sailed and commanded the expedition.</summary>
        public bool IsGrand => Commander.Position == 1;
    }
}