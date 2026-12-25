using System.Text.Json;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Service totals and the watch immediately before an exclusive press deadline.</summary>
/// <param name="EndUtc">Cutoff represented by this snapshot.</param>
/// <param name="Watch">Appointment still in force at close, if any.</param>
/// <param name="WatchGrade">Grade at close, unaffected by later voyages.</param>
/// <param name="Totals">Cumulative service since commissioning.</param>
public sealed record GazetteClose(DateTimeOffset EndUtc, CrabWatch? Watch, int? WatchGrade, GazetteClose.Figures Totals)
{
    /// <summary>Captures the latest elapsed deadline before a call or naming can change the closing facts.</summary>
    /// <param name="settings">Settings saved in the same transaction as the change.</param>
    /// <param name="navy">Navy before any mobilisation, credit, or assignment.</param>
    /// <param name="now">Effective UTC time of the change.</param>
    public static void BeforeChange(CrabSettings settings, Navy navy, DateTimeOffset now)
    {
        // The First Issue takes its own snapshot. Thereafter only the latest unreserved deadline is needed for catch-up.
        if (settings.GazetteClose is null)
            return;

        DateTimeOffset end = GazetteIssue.Deadline(now);

        if (Read(settings.GazetteClose).EndUtc < end)
            settings.GazetteClose = Capture(end, navy, settings.Watches).Write();
    }

    /// <summary>Reads a saved closing snapshot.</summary>
    /// <param name="json">The guild’s persisted closing facts.</param>
    /// <returns>Verified deserialisation of the snapshot.</returns>
    public static GazetteClose Read(string json) =>
        JsonSerializer.Deserialize<GazetteClose>(json) ?? throw new InvalidDataException("Invalid Gazette close.");

    /// <summary>Freezes a close when the Navy still represents the state before the cutoff.</summary>
    /// <param name="end">Exclusive UTC cutoff.</param>
    /// <param name="navy">The unmodified closing Navy.</param>
    /// <param name="watches">Committed watch appointments.</param>
    /// <returns>The cumulative totals and revision-safe closing appointment.</returns>
    public static GazetteClose Capture(DateTimeOffset end, Navy navy, string? watches)
    {
        CrabWatch? watch = CrabWatch.Current(watches).ValueOrDefault;

        if (watch?.AppointedAtUtc >= end)
            throw new InvalidDataException("The closing watch was not preserved.");

        int? grade = watch is null ? null : navy.ByServiceNumber(watch.Officer.Number).Rank.Grade;
        long inspections = 0L;
        long expeditions = 0L;
        long fleets = 0L;
        long armadas = 0L;

        // A voyage gives precisely one command but can give thousands of expedition credits.
        checked
        {
            foreach (Crab officer in navy.Personnel)
            {
                inspections += officer.Inspections;
                expeditions += officer.Commands;
                fleets += officer.GrandFleetCommands;
                armadas += officer.GrandArmadaCommands;
            }
        }

        return new GazetteClose(end, watch, grade, new Figures(inspections, expeditions, fleets, armadas));
    }

    /// <summary>Serialises only counters and the appointment reference, without storing a name.</summary>
    /// <returns>JSON for the guild’s closing snapshot.</returns>
    public string Write() => JsonSerializer.Serialize(this);

    /// <summary>Consistently recorded dockyard counters, cumulative or for a single reporting interval.</summary>
    /// <param name="Inspections">Solo calls.</param>
    /// <param name="Expeditions">Voyages of two or more officers.</param>
    /// <param name="GrandFleets">Fleets commanded by the serving Admiral of the Fleet.</param>
    /// <param name="GrandArmadas">Armadas commanded by the serving Admiral of the Fleet.</param>
    public sealed record Figures(long Inspections, long Expeditions, long GrandFleets, long GrandArmadas)
    {
        /// <summary>Subtracts the preceding issue’s closing totals.</summary>
        /// <param name="previous">Prior counters, absent only for the First Issue.</param>
        /// <returns>Counts for exactly the new coverage interval.</returns>
        public Figures Since(Figures? previous)
        {
            if (previous is null)
                return this;

            Figures difference = new Figures(
                Inspections - previous.Inspections,
                Expeditions - previous.Expeditions,
                GrandFleets - previous.GrandFleets,
                GrandArmadas - previous.GrandArmadas);

            if (difference is { Inspections: < 0 } or { Expeditions: < 0 } or { GrandFleets: < 0 } or { GrandArmadas: < 0 })
                throw new InvalidDataException("Cumulative dockyard totals decreased.");

            return difference;
        }
    }
}