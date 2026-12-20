using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

[Table("crab_promotions")]
[PrimaryKey(nameof(GuildId), nameof(InteractionId), nameof(ServiceNumber))]
public sealed class CrabPromotion
{
    public ulong GuildId { get; init; }
    public ulong InteractionId { get; init; }
    public int ServiceNumber { get; init; }
    public DateTimeOffset OccurredAtUtc { get; init; }
    public int FromGrade { get; init; }
    public int ToGrade { get; init; }
    public long NameRevision { get; init; }
}
