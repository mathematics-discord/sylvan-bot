using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>A named ordinary promotion retained until its reporting day is published.</summary>
[Table("crab_promotions")]
[Index(nameof(GuildId), nameof(OccurredAtUtc))]
[PrimaryKey(nameof(GuildId), nameof(InteractionId), nameof(ServiceNumber))]
public sealed class CrabPromotion
{
    /// <summary>The guild that owns the Navy.</summary>
    public ulong GuildId { get; init; }

    /// <summary>Call that caused the promotion, even if the officer did not sail.</summary>
    public ulong InteractionId { get; init; }

    /// <summary>Permanent service number from 1 to 5,000.</summary>
    public int ServiceNumber { get; init; }

    /// <summary>Effective call time that determines the UTC reporting day.</summary>
    public DateTimeOffset OccurredAtUtc { get; init; }

    /// <summary>Grade immediately before dispatch.</summary>
    public int FromGrade { get; init; }

    /// <summary>Grade after credit and reranking.</summary>
    public int ToGrade { get; init; }

    /// <summary>Revision at promotion. Later names cannot substitute for it.</summary>
    public long NameRevision { get; init; }
}