namespace SylvanBot.Application.Features.Crabs;

public union Honour(Honour.Succession, Promotion)
{
    // Both officers are shown at dispatch, before the new incumbent takes office.
    public sealed record Succession(RankedCrab Outgoing, RankedCrab Incoming, DateTimeOffset EffectiveAtUtc)
    {
        public bool IsRestoration => Incoming.Crab.CareerHigh == 10;
    }
}
