using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>One closed UTC day retained for publication or repair.</summary>
[Table("crab_editions")]
[PrimaryKey(nameof(GuildId), nameof(Day))]
public sealed class CrabEdition
{
    /// <summary>The guild that owns the Navy.</summary>
    public ulong GuildId { get; init; }

    /// <summary>Reporting date, which can precede the issue date by several days.</summary>
    public DateOnly Day { get; init; }

    /// <summary>Versioned Gazette JSON with event-time revisions and no officer names.</summary>
    [Column(TypeName = "jsonb")]
    public required string Proceedings { get; init; }
}