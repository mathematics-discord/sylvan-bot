using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Per-guild caller record, updated atomically with Navy credit.</summary>
[Table("crab_players")]
[PrimaryKey(nameof(GuildId), nameof(UserId))]
public sealed class CrabPlayer
{
    /// <summary>The guild that owns the Navy.</summary>
    public ulong GuildId { get; init; }

    /// <summary>Member whose calls contribute to this record.</summary>
    public ulong UserId { get; init; }

    /// <summary>Effective time of the last accepted call, which starts the cooldown.</summary>
    public DateTimeOffset LastInvokedAt { get; private set; }

    /// <summary>Largest crew called, including the original integer record.</summary>
    public int PersonalBest { get; private set; }

    /// <summary>Dispatch CP of the best call, zero for historical count-only scores.</summary>
    public int BestCp { get; private set; }

    /// <summary>Lower sums win ties on count and CP. Legacy sums can be unknown.</summary>
    public int? BestPositionSum { get; private set; }

    /// <summary>Effective time of the best call, absent for a legacy score.</summary>
    public DateTimeOffset? BestAchievedAtUtc { get; private set; }

    /// <summary>Latest credited interaction, absent for callers with only legacy history.</summary>
    public ulong? LastInteractionId { get; private set; }

    /// <summary>Twice the reference wins plus ties. Zero is a measured result.</summary>
    public int? BestDistinction { get; internal set; }

    /// <summary>Active strength at dispatch, unknown for count-only scores.</summary>
    public int? BestNavySize { get; internal set; }

    /// <summary>Zero for counts, one for historical crews, two for the active list.</summary>
    public int BestScoringVersion { get; internal set; }

    /// <summary>The comparable best, preserving missing legacy tie-breakers.</summary>
    [NotMapped]
    public CrabScore Best => new CrabScore(
        PersonalBest,
        BestCp,
        BestPositionSum.HasValue ? new Optional<int>(BestPositionSum.Value) : default,
        BestAchievedAtUtc.HasValue ? new Optional<DateTimeOffset>(BestAchievedAtUtc.Value) : default,
        BestDistinction.HasValue ? new Optional<int>(BestDistinction.Value) : default,
        BestNavySize.HasValue ? new Optional<int>(BestNavySize.Value) : default,
        BestScoringVersion);

    internal void Accept(ulong interactionId, DateTimeOffset now, CrabScore best)
    {
        LastInteractionId = interactionId;
        LastInvokedAt = now;
        PersonalBest = best.Count;
        BestCp = best.Cp;
        BestDistinction = best.Distinction.HasValue ? best.Distinction.Value : null;
        BestNavySize = best.NavySize.HasValue ? best.NavySize.Value : null;
        BestScoringVersion = best.ScoringVersion;
        BestPositionSum = best.PositionSum.HasValue ? best.PositionSum.Value : null;
        BestAchievedAtUtc = best.AchievedAtUtc.HasValue ? best.AchievedAtUtc.Value : null;
    }
}