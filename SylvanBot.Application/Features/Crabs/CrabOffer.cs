namespace SylvanBot.Application.Features.Crabs;

/// <summary>Authority to name one inspected officer before the original deadline.</summary>
/// <param name="GuildId">The guild that owns the Navy.</param>
/// <param name="ChannelId">Original gameplay channel.</param>
/// <param name="SummonerId">Only member allowed to submit.</param>
/// <param name="CallId">Interaction that produced the inspection.</param>
/// <param name="ServiceNumber">Permanent service number from 1 to 5,000.</param>
/// <param name="Revision">Name revision seen at inspection.</param>
/// <param name="ExpiresUtc">Exclusive UTC deadline, unchanged by retries.</param>
public sealed record CrabOffer(
    ulong GuildId,
    ulong ChannelId,
    ulong SummonerId,
    ulong CallId,
    int ServiceNumber,
    long Revision,
    DateTimeOffset ExpiresUtc)
{
    /// <summary>Maximum current names held by one member in one guild.</summary>
    public const int Limit = 16;

    /// <summary>Checks the origin, owner, deadline, and service number before consuming a control.</summary>
    /// <param name="guildId">Invoking guild.</param>
    /// <param name="channelId">Interaction channel.</param>
    /// <param name="userId">Authenticated submitter.</param>
    /// <param name="now">Current UTC instant.</param>
    /// <returns>True if the offer can be presented for the separate officer and quota checks.</returns>
    public bool Allows(ulong guildId, ulong channelId, ulong userId, DateTimeOffset now) =>
        GuildId == guildId && ChannelId == channelId && SummonerId == userId && now < ExpiresUtc && ServiceNumber is >= 1 and <= Navy.Size;

    internal bool IsCurrent(Crab officer, CrabSettings? settings, ulong userId, DateTimeOffset now) =>
        settings is not null
        && Allows(officer.GuildId, settings.GameplayChannel, userId, now)
        && officer.ServiceNumber == ServiceNumber
        && !officer.Name.HasValue
        && officer.NameRevision == Revision;
}