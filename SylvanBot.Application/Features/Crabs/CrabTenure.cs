namespace SylvanBot.Application.Features.Crabs;

/// <summary>One uninterrupted term in supreme command, including the inaugural term.</summary>
public sealed class CrabTenure
{
    /// <summary>The guild that owns the Navy.</summary>
    public ulong GuildId { get; init; }

    /// <summary>One-based appointment sequence across all holders in the guild.</summary>
    public long Sequence { get; init; }

    /// <summary>Permanent service number of the appointed officer.</summary>
    public int Holder { get; init; }

    /// <summary>Effective UTC appointment time, which can coincide with relief.</summary>
    public DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>Effective UTC relief time, absent only for the current term.</summary>
    public DateTimeOffset? EndedAtUtc { get; internal set; }

    /// <summary>Call that changed command, absent for the inaugural appointment.</summary>
    public ulong? InteractionId { get; init; }

    /// <summary>Incoming officer’s name revision at accession, absent if unrecorded.</summary>
    public long? IncomingRevision { get; init; }

    /// <summary>Predecessor’s name revision on relief, absent if unrecorded.</summary>
    public long? OutgoingRevision { get; init; }
}