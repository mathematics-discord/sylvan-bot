using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

[Table("crab_editions")]
[PrimaryKey(nameof(GuildId), nameof(Day))]
public sealed class CrabEdition
{
    public ulong GuildId { get; init; }
    public DateOnly Day { get; init; }

    [Column(TypeName = "jsonb")]
    public required string Proceedings { get; init; }
}
