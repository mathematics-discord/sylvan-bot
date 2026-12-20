namespace SylvanBot.Application.Features.Crabs;

public union CrabSummon(CrabSummon.Accepted, NavyResult.Cooldown, CrabSummon.Refusal, CrabSummon.Unconfirmed)
{
    public enum Refusal
    {
        MissingSetup,
        WrongChannel,
        Duplicate,
        Stale,
    }

    public union Deployment(RankedCrab, Voyage);

    public sealed record Accepted(Dispatch Dispatch, Deployment Deployment, Optional<CrabScore> PreviousBest);

    public sealed record Voyage(
        Formation Formation,
        RankedCrab Commander,
        RankedCrab[] Manifest,
        Honour[] Honours,
        Optional<Accession> Accession)
    {
        public bool IsGrand => Commander.Position == 1;
    }

    public sealed record Accession(long Sequence, long TermNumber, int Predecessor, TimeSpan OutgoingDuration);

    public sealed record Unconfirmed(ulong InteractionId, Exception Error);
}
