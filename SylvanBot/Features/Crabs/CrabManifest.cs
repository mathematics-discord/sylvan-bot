using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

/// <summary>Temporary expedition payload containing frozen dispatch facts without names.</summary>
/// <param name="GuildId">The guild that owns the Navy.</param>
/// <param name="ChannelId">Channel containing the expedition message.</param>
/// <param name="CallId">Interaction that called the crew.</param>
/// <param name="DispatchedUtc">Effective UTC time of the accepted call.</param>
/// <param name="Formation">Size category at dispatch.</param>
/// <param name="Grand">Whether the incumbent commanded.</param>
/// <param name="Cp">Combined dispatch power.</param>
/// <param name="Commander">Service number of the commanding officer.</param>
/// <param name="Rows">All participants in frozen display order.</param>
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
    /// <summary>Officers per private page, including room for insignia and linked naming credits.</summary>
    public const int PageSize = 16;

    /// <summary>Scoring rules at dispatch. Earlier Valkey payloads use the original Navy and omit the score details.</summary>
    public int ScoringVersion { get; init; } = 1;

    /// <summary>Dispatch strength, absent on legacy manifests.</summary>
    public int? NavySize { get; init; }

    /// <summary>Exact sampled score, absent on legacy manifests.</summary>
    public int? Distinction { get; init; }

    /// <summary>Position sum before service credit, absent on legacy manifests.</summary>
    public int? PositionSum { get; init; }

    /// <summary>Exclusive deadline 24 hours after dispatch, shared by all viewers.</summary>
    public DateTimeOffset ExpiresUtc => DispatchedUtc.AddHours(24);

    /// <summary>Captures the pre-credit crew and commander for subsequent private viewing.</summary>
    /// <param name="channelId">Channel containing the public report.</param>
    /// <param name="callId">Credited interaction ID.</param>
    /// <param name="dispatch">Original call score and time.</param>
    /// <param name="voyage">Voyage with participants in display order.</param>
    /// <returns>A manifest whose names must be resolved using each stored revision.</returns>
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
            rows)
        {
            ScoringVersion = dispatch.Score.ScoringVersion,
            NavySize = dispatch.Score.NavySize.Value,
            Distinction = dispatch.Score.Distinction.Value,
            PositionSum = dispatch.Score.PositionSum.Value,
        };
    }

    /// <summary>One officer as dispatched, independent of later rank changes.</summary>
    /// <param name="Number">Permanent service number from 1 to 5,000.</param>
    /// <param name="Grade">Numeric rank grade before expedition credit.</param>
    /// <param name="Revision">Name revision at dispatch.</param>
    public sealed record Row(int Number, int Grade, long Revision);
}
