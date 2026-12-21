using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Guild destinations, commissioning boundary, and durable publication progress.</summary>
[Table("crab_settings")]
[PrimaryKey(nameof(GuildId))]
public sealed class CrabSettings
{
    /// <summary>The guild that owns the Navy.</summary>
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public ulong GuildId { get; init; }

    /// <summary>Original gameplay channel retained to locate the legacy leaderboard.</summary>
    public ulong ChannelId { get; set; }

    /// <summary>Legacy leaderboard post, zero after verified cleanup or if never posted.</summary>
    public ulong MessageId { get; set; }

    /// <summary>Explicit play destination, absent until configured with separate boards.</summary>
    public ulong? GameplayChannelId { get; set; }

    /// <summary>Ordered board destination, absent for an original single-channel setup.</summary>
    public ulong? BoardChannelId { get; set; }

    /// <summary>Start of the inaugural term, absent until the roster is created.</summary>
    public DateTimeOffset? CommissionedAtUtc { get; set; }

    /// <summary>Last date closed by the former daily job. This is not a publication receipt.</summary>
    public DateOnly? ClosedThrough { get; set; }

    /// <summary>Publication checkpoint JSON, absent before the first reservation.</summary>
    [Column(TypeName = "jsonb")]
    public string? Publication { get; set; }

    /// <summary>Last completed establishment conversion, independent of the schema version.</summary>
    public int ActVersion { get; set; }

    /// <summary>Latest watch appointment, including older arrays written by the daily job.</summary>
    [Column(TypeName = "jsonb")]
    public string? Watches { get; set; }

    /// <summary>Last press cutoff or elapsed deadline captured before a new period’s first change.</summary>
    [Column(TypeName = "jsonb")]
    public string? GazetteClose { get; set; }

    /// <summary>Bound subscription role, independent of the announcements role.</summary>
    public ulong? GazetteRoleId { get; set; }

    /// <summary>Identity of an unfinished Discord role creation or rename.</summary>
    public Guid? GazetteRoleCreation { get; set; }

    /// <summary>Order 02 obligation and receipt, absent outside the original production conversion.</summary>
    [Column(TypeName = "jsonb")]
    public string? Proclamation { get; set; }

    /// <summary>Effective play destination including the single-channel fallback.</summary>
    public ulong GameplayChannel => GameplayChannelId ?? ChannelId;
}
