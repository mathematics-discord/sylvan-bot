namespace SylvanBot.Application.Features.Crabs;

/// <summary>One permanent officer, as recorded at a particular point in their career.</summary>
/// <param name="GuildId">The guild that owns the Navy.</param>
/// <param name="ServiceNumber">Permanent service number from 1 to 5,000.</param>
/// <param name="TiePosition">Permanent one-based precedence among equally experienced officers, subject to incumbent priority.</param>
/// <param name="CareerHigh">Highest grade ever held, or -1 for a reservist who has never held rank.</param>
public sealed partial record Crab(ulong GuildId, int ServiceNumber, int TiePosition, int CareerHigh)
{
    /// <summary>Only active officers hold rank and may answer calls.</summary>
    public bool Active { get; init; }

    /// <summary>Permanent seniority granted on recall. This never counts as service.</summary>
    public long Adjustment { get; init; }

    /// <summary>Credit used for active appointments.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public long Seniority => checked(Expeditions + Adjustment);

    /// <summary>Inspection holding this number for naming. Authority still requires the bound offer.</summary>
    public ulong? OfferId { get; init; }

    /// <summary>Exclusive deadline of the current reservation, absent alongside the call ID.</summary>
    public DateTimeOffset? OfferExpiresUtc { get; init; }

    /// <summary>Expeditions sailed, including those commanded.</summary>
    public long Expeditions { get; init; }

    /// <summary>Solo inspections, which confer no expedition credit.</summary>
    public long Inspections { get; init; }

    /// <summary>Expeditions led as the most senior officer at dispatch.</summary>
    public long Commands { get; init; }

    /// <summary>Ships commanded whilst holding supreme command.</summary>
    public long GrandShipCommands { get; init; }

    /// <summary>Squadrons commanded whilst holding supreme command.</summary>
    public long GrandSquadronCommands { get; init; }

    /// <summary>Task Groups commanded whilst holding supreme command.</summary>
    public long GrandTaskGroupCommands { get; init; }

    /// <summary>Flotillas commanded whilst holding supreme command.</summary>
    public long GrandFlotillaCommands { get; init; }

    /// <summary>Fleets commanded whilst holding supreme command.</summary>
    public long GrandFleetCommands { get; init; }

    /// <summary>Armadas commanded whilst holding supreme command.</summary>
    public long GrandArmadaCommands { get; init; }

    /// <summary>Largest expedition sailed with, or zero before the first voyage.</summary>
    public int LargestForce { get; init; }

    /// <summary>Time of the first inspection or expedition, absent until the first call.</summary>
    public Optional<DateTimeOffset> FirstSeenUtc { get; init; }

    /// <summary>Current public name, absent before naming or after removal.</summary>
    public Optional<string> Name { get; init; }

    /// <summary>Member currently credited for the name, absent for unnamed officers.</summary>
    public Optional<ulong> NamedBy { get; init; }

    /// <summary>When the current name was accepted, absent for unnamed officers.</summary>
    public Optional<DateTimeOffset> NamedAtUtc { get; init; }

    /// <summary>
    /// Changes on every assignment and removal. A manifest may show the current name only while this revision matches
    /// the one frozen at dispatch.
    /// </summary>
    public long NameRevision { get; init; }
}