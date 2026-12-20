using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

internal static class CrabPages
{
    /// <summary>Renders an officer’s service totals and current attribution.</summary>
    /// <param name="service">Consistent service snapshot.</param>
    /// <param name="icon">Resolves application emoji, with an empty string for missing artwork.</param>
    /// <returns>Private record text.</returns>
    public static string Inspect(CrabRecords.Service service, Func<string, string> icon)
    {
        Crab crab = service.Crab;
        var rank = service.Officer.TryGet(out RankedCrab? member)
            ? $"{icon(member.Rank.PortraitKey)} **{Identity(member)}** · position {member.Position} · {member.Rank.Cp} CP"
            : $"**Naval Reserve · Nº {crab.ServiceNumber:D4}**";
        var high = crab.CareerHigh < 0 ? "No appointment yet" : CrabRank.ForGrade(crab.CareerHigh).Title;
        var attribution = crab.NamedBy.HasValue ? $"Named by <@{crab.NamedBy.Value}> {Time(crab.NamedAtUtc.Value)}" : "Unnamed";
        var sighting = crab.FirstSeenUtc.HasValue ? Time(crab.FirstSeenUtc.Value) : "Not yet sighted";

        return $"{rank}\n{attribution}\nFirst sighting · {sighting}\nCareer high · {high}\n"
            + $"Inspections · {crab.Inspections}\nExpeditions · {crab.Expeditions}\nLargest force · {crab.LargestForce}\n"
            + $"Adjustment · {crab.Adjustment}\nEffective seniority · {crab.Seniority}\nCommands · {crab.Commands}\n"
            + $"Grand commands · {crab.GrandShipCommands} Ships, {crab.GrandSquadronCommands} Squadrons, "
            + $"{crab.GrandTaskGroupCommands} Task Groups, {crab.GrandFlotillaCommands} Flotillas, "
            + $"{crab.GrandFleetCommands} Fleets, and {crab.GrandArmadaCommands} Armadas\n"
            + $"Supreme command · {service.Terms} terms totalling {Duration(service.InCommand)}";
    }

    /// <summary>Renders a page in dispatch order, withholding any name whose revision changed.</summary>
    /// <param name="manifest">Frozen expedition facts.</param>
    /// <param name="page">Zero-based page.</param>
    /// <param name="live">Current officers keyed by service number.</param>
    /// <param name="icon">Resolves application emoji, with an empty string for missing artwork.</param>
    /// <returns>Up to twenty rows with the command marker and dispatch CP.</returns>
    public static string Manifest(CrabManifest manifest, int page, IReadOnlyDictionary<int, Crab> live, Func<string, string> icon)
    {
        var formation = FormationName(manifest.Formation, manifest.Grand);
        var header = $"{formation} · {manifest.Cp} CP · {Time(manifest.DispatchedUtc)} · Page {page + 1}/{(manifest.Rows.Length + 19) / 20}";

        if (manifest.Distinction is { } distinction)
            header += $" · Distinction {Percent(distinction)} · {manifest.Rows.Length} of {manifest.NavySize} active · position sum {manifest.PositionSum}";

        (string, string)[] lines = manifest.Rows
            .Skip(page * 20)
            .Take(20)
            .Select(row =>
            {
                CrabRank rank = CrabRank.ForGrade(row.Grade);
                var current = live.TryGetValue(row.Number, out Crab? crab) && crab.NameRevision == row.Revision;
                var name = current ? crab!.Name.ValueOrDefault : null;
                var command = row.Number == manifest.Commander ? " · In command" : "";
                return (icon(rank.SleeveKey), $"{Identity(rank, row.Number, name)} · {rank.Cp} CP{command}");
            })
            .ToArray();

        return Fit(header, lines);
    }

    /// <summary>Shows each holder’s current identity alongside their appointment and personal term numbers.</summary>
    /// <param name="history">Appointment page with a fixed upper bound.</param>
    /// <param name="page">Zero-based page.</param>
    /// <param name="now">UTC observation after reading the snapshot, used for open terms.</param>
    /// <param name="icon">Resolves application emoji, with an empty string for missing artwork.</param>
    /// <returns>Private history text with complete durations.</returns>
    public static string History(CrabRecords.History history, int page, DateTimeOffset now, Func<string, string> icon)
    {
        var header = $"Supreme command · current names shown for past holders · Page {page + 1}/{(history.LatestAppointment + 19) / 20}";
        CrabRank rank = CrabRank.ForGrade(10);

        (string, string)[] lines = history.Rows
            .Select(term =>
            {
                var holder = Identity(rank, term.Holder.ServiceNumber, term.Holder.Name.ValueOrDefault);
                var end = term.End.HasValue ? Time(term.End.Value) : "present";
                var duration = Duration((term.End ?? now) - term.Start);

                return (icon(rank.SleeveKey),
                    $"Nº {term.AppointmentSequence} {holder} · term Nº {term.HolderTermNumber} · {Time(term.Start)} – {end} · {duration}");
            })
            .ToArray();

        return Fit(header, lines);
    }

    /// <summary>Builds a private page, omitting navigation when the session could not be saved.</summary>
    /// <param name="text">Rendered page content.</param>
    /// <param name="page">Zero-based current page.</param>
    /// <param name="view">Viewer authority and page bounds.</param>
    /// <param name="token">Opaque session reference, absent when controls are unavailable.</param>
    /// <returns>A Components V2 page with valid navigation buttons when available.</returns>
    public static MessageComponent Build(string text, int page, CrabControls.View view, string? token)
    {
        ComponentBuilderV2 card = new ComponentBuilderV2()
            .WithTextDisplay(text);

        if (token is null)
            return card.Build();

        var last = view.Pages - 1;
        var prefix = $"cr3:turn:{view.Kind}:{token}:{page}:";

        ActionRowBuilder turns = new ActionRowBuilder()
            .WithButton("First", prefix + "first", ButtonStyle.Secondary, disabled: page == 0)
            .WithButton("Previous", prefix + "prev", ButtonStyle.Secondary, disabled: page == 0)
            .WithButton("Next", prefix + "next", ButtonStyle.Secondary, disabled: page == last)
            .WithButton("Last", prefix + "last", ButtonStyle.Secondary, disabled: page == last);

        return card
            .WithActionRow(turns)
            .Build();
    }

    private static string Fit(string header, (string Lace, string Text)[] rows)
    {
        IEnumerable<string> decorated = rows
            .Select(row => $"{row.Lace} {row.Text}".TrimStart());

        var body = string.Join(separator: '\n', decorated);
        var full = $"### {header}\n{body}";
        // Leave room for the notice if storing the viewer's controls fails.
        const int budget = 4000 - 32;

        if (full.Length <= budget)
            return full;

        if (header.Length + 1 + body.Length <= budget)
            return $"{header}\n{body}";

        IEnumerable<string> plain = rows
            .Select(row => row.Text);

        return header + "\n" + string.Join(separator: '\n', plain);
    }

    private static string Time(DateTimeOffset utc) => $"<t:{utc.ToUnixTimeSeconds()}:f>";
}