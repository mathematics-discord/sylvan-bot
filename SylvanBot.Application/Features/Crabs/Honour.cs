namespace SylvanBot.Application.Features.Crabs;

/// <summary>A public change of command or named career milestone.</summary>
public union Honour(Honour.Succession, Promotion)
{
    /// <summary>The two officers at dispatch, before the new incumbent receives supreme rank.</summary>
    /// <param name="Outgoing">Officer relieved.</param>
    /// <param name="Incoming">Officer taking command.</param>
    /// <param name="EffectiveAtUtc">Effective UTC call time.</param>
    public sealed record Succession(RankedCrab Outgoing, RankedCrab Incoming, DateTimeOffset EffectiveAtUtc)
    {
        /// <summary>True when the incoming officer previously attained supreme rank.</summary>
        public bool IsRestoration => Incoming.Crab.CareerHigh == 10;
    }
}