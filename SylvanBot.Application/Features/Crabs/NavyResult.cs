namespace SylvanBot.Application.Features.Crabs;

public union NavyResult(NavyResult.Inspection, NavyResult.Expedition, NavyResult.Cooldown)
{
    public sealed record Cooldown(DateTimeOffset RetryAtUtc);

    public sealed record Inspection(Dispatch Dispatch, RankedCrab Officer, CrabChange Change, Navy Navy)
    {
        public Optional<RankedCrab> NamingCandidate => Officer.Crab.Name.HasValue ? default : new Optional<RankedCrab>(Officer);
    }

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
        public bool IsGrand => Commander.Position == 1;
    }
}
