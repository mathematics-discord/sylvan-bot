namespace SylvanBot.Application.Features.Crabs;

/// <summary>Outcome of one call, separating refusals from confirmed and uncertain writes.</summary>
public union CrabSummon(CrabSummon.Accepted, NavyResult.Cooldown, CrabSummon.WrongChannel, CrabSummon.Refusal, CrabSummon.Unconfirmed)
{
    /// <summary>A refusal before any new draw.</summary>
    public enum Refusal
    {
        /// <summary>There is no gameplay channel for this guild.</summary>
        MissingSetup,

        /// <summary>The caller’s latest credited interaction has this ID.</summary>
        Duplicate,

        /// <summary>The interaction predates the caller’s last accepted call.</summary>
        Stale,
    }

    /// <summary>Officer inspected or expedition dispatched, ready for presentation.</summary>
    public union Deployment(RankedCrab, Voyage);

    /// <summary>The command was issued outside the configured play channel.</summary>
    /// <param name="ChannelId">Current gameplay channel in the invoking guild.</param>
    public sealed record WrongChannel(ulong ChannelId);

    /// <summary>Delivery data for one draw. The game returns it only after confirming persistence.</summary>
    /// <param name="Dispatch">Caller, dispatch score, and personal record outcome.</param>
    /// <param name="Deployment">Inspected officer or voyage as dispatched.</param>
    /// <param name="PreviousBest">Superseded score, present only for an improvement.</param>
    public sealed record Accepted(Dispatch Dispatch, Deployment Deployment, Optional<CrabScore> PreviousBest)
    {
        /// <summary>Whether the accepted call changes personnel standings or a player’s record.</summary>
        public bool ChangesBoards => Dispatch.Record != RecordChange.Unchanged || Deployment is Voyage;
    }

    /// <summary>Expedition facts needed after credit, without retaining the whole Navy.</summary>
    /// <param name="Formation">Size category at dispatch.</param>
    /// <param name="Commander">Most senior participant before credit.</param>
    /// <param name="Manifest">Crew in frozen presentation order.</param>
    /// <param name="Honours">Immediate promotions and any change of command.</param>
    /// <param name="Accession">Term details only for a succession.</param>
    public sealed record Voyage(
        Formation Formation,
        RankedCrab Commander,
        RankedCrab[] Manifest,
        Honour[] Honours,
        Optional<Accession> Accession)
    {
        /// <summary>Whether the incumbent commanded this voyage at dispatch.</summary>
        public bool IsGrand => Commander.Position == 1;
    }

    /// <summary>Tenure details for the change of command announcement.</summary>
    /// <param name="HolderTermNumber">One-based appointment count for the incoming officer.</param>
    /// <param name="OutgoingDuration">Full term just completed, possibly zero on inauguration.</param>
    public sealed record Accession(long HolderTermNumber, TimeSpan OutgoingDuration);

    /// <summary>The database may have committed the draw. Neither delivery nor another draw is safe.</summary>
    /// <param name="InteractionId">Interaction to investigate.</param>
    /// <param name="Error">Write failure and any subsequent verification failure.</param>
    public sealed record Unconfirmed(ulong InteractionId, Exception Error);
}