using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

public sealed record CrabManifest(
    ulong GuildId,
    ulong ChannelId,
    ulong CallId,
    DateTimeOffset DispatchedUtc,
    Formation Formation,
    bool Grand,
    int Cp,
    int Commander,
    CrabManifest.Row[] Rows)
{
    public DateTimeOffset ExpiresUtc => DispatchedUtc.AddHours(24);

    public static CrabManifest Freeze(ulong channelId, ulong callId, Dispatch dispatch, CrabSummon.Voyage voyage)
    {
        Row[] rows = voyage.Manifest
            .Select(member => new Row(member.Crab.ServiceNumber, member.Rank.Grade, member.Crab.NameRevision))
            .ToArray();

        return new CrabManifest(
            voyage.Commander.Crab.GuildId,
            channelId,
            callId,
            dispatch.Score.AchievedAtUtc.Value,
            voyage.Formation,
            voyage.IsGrand,
            dispatch.Score.Cp,
            voyage.Commander.Crab.ServiceNumber,
            rows);
    }

    public sealed record Row(int Number, int Grade, long Revision);
}
