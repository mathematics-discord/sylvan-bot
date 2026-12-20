namespace SylvanBot.Application.Features.Crabs;

public sealed record CrabOffer(
    ulong GuildId,
    ulong ChannelId,
    ulong SummonerId,
    ulong CallId,
    int ServiceNumber,
    long Revision,
    DateTimeOffset ExpiresUtc)
{
    public const int Limit = 16;

    public bool Allows(ulong guildId, ulong channelId, ulong userId, DateTimeOffset now) =>
        GuildId == guildId && ChannelId == channelId && SummonerId == userId && now < ExpiresUtc && ServiceNumber is >= 1 and <= Navy.Size;

    internal bool IsCurrent(Crab officer, CrabSettings? settings, ulong userId, DateTimeOffset now) =>
        settings is not null && Allows(officer.GuildId, settings.GameplayChannel, userId, now)
        && officer.ServiceNumber == ServiceNumber && !officer.Name.HasValue && officer.NameRevision == Revision;
}
