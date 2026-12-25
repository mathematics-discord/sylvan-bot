using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

internal static class CrabPages
{
    /// <summary>Renders an officer’s service totals and current attribution.</summary>
    /// <param name="service">Consistent service snapshot.</param>
    /// <param name="icon">Resolves application emoji, with an empty string for missing artwork.</param>
    /// <param name="members">Account names for the naming credit.</param>
    /// <returns>Private record text.</returns>
    public static string Inspect(CrabRecords.Service service, Func<string, string> icon, CrabBoardMembers members)
    {
        Crab crab = service.Crab;

        string rank = service.Officer.TryGet(out RankedCrab? member)
            ? $"{icon(member.Rank.PortraitKey)} {Identity(member)} · position {member.Position} · {member.Rank.Cp} CP"
            : $"**Naval Reserve** · {Officer(crab.ServiceNumber, crab)}";

        string high = crab.CareerHigh < 0 ? "No appointment yet" : $"**{CrabRank.ForGrade(crab.CareerHigh).Title}**";
        string attribution = crab.NamedBy.HasValue ? $"Named by {members.Namer(crab.NamedBy.Value)} {Time(crab.NamedAtUtc.Value)}" : "Unnamed";
        string sighting = crab.FirstSeenUtc.HasValue ? Time(crab.FirstSeenUtc.Value) : "Not yet sighted";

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
    /// <param name="members">Cached usernames for officers whose names still match.</param>
    /// <returns>Complete manifest rows with the command marker and dispatch CP.</returns>
    public static string Manifest(
        CrabManifest manifest,
        int page,
        IReadOnlyDictionary<int, Crab> live,
        Func<string, string> icon,
        CrabBoardMembers? members = null)
    {
        members ??= new CrabBoardMembers(_ => null);
        string formation = FormationName(manifest.Formation, manifest.Grand);
        string header = $"{formation} · {manifest.Cp} CP\n{Time(manifest.DispatchedUtc)}";

        if (manifest.Distinction is { } distinction)
            header += $" · {manifest.Rows.Length} of {manifest.NavySize} active · Distinction **{Percent(distinction)}**";

        header += PageLabel(page, manifest.Rows.Length, CrabManifest.PageSize);

        (string, string)[] lines = manifest.Rows
            .Skip(page * CrabManifest.PageSize)
            .Take(CrabManifest.PageSize)
            .Select(row =>
            {
                CrabRank rank = CrabRank.ForGrade(row.Grade);
                Crab? officer = Resolve(row.Number, row.Revision, live);
                string command = row.Number == manifest.Commander ? " · 👑 In command" : "";
                string text = $"{Identity(rank, row.Number, officer)} · {rank.Cp} CP{command}{Credit(officer, members)}";
                return (icon(rank.SleeveKey), text);
            })
            .ToArray();

        return Fit(header, lines);
    }

    /// <summary>Shows each holder’s current identity alongside their appointment and personal term numbers.</summary>
    /// <param name="history">Appointment page with a fixed upper bound.</param>
    /// <param name="page">Zero-based page.</param>
    /// <param name="now">UTC observation after reading the snapshot, used for open terms.</param>
    /// <param name="icon">Resolves application emoji, with an empty string for missing artwork.</param>
    /// <param name="members">Cached usernames for the current credits.</param>
    /// <returns>Private history text with complete durations.</returns>
    public static string History(
        CrabRecords.History history,
        int page,
        DateTimeOffset now,
        Func<string, string> icon,
        CrabBoardMembers? members = null)
    {
        members ??= new CrabBoardMembers(_ => null);

        string header = "Supreme command · current names shown for past holders"
            + PageLabel(page, history.LatestAppointment, CrabRecords.History.PageSize);

        CrabRank rank = CrabRank.ForGrade(10);

        (string, string)[] lines = history.Rows
            .Select(term =>
            {
                string holder = Identity(rank, term.Holder.ServiceNumber, term.Holder) + Credit(term.Holder, members);
                string end = term.End.HasValue ? Time(term.End.Value) : "present";
                string duration = Duration((term.End ?? now) - term.Start);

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

        if (token is null || view.Pages <= 1)
            return card.Build();

        int last = view.Pages - 1;
        string prefix = $"cr3:turn:{view.Kind}:{token}:{page}:";

        ActionRowBuilder turns = new ActionRowBuilder()
            .WithButton("First", prefix + "first", ButtonStyle.Secondary, disabled: page == 0)
            .WithButton("Previous", prefix + "prev", ButtonStyle.Secondary, disabled: page == 0)
            .WithButton("Next", prefix + "next", ButtonStyle.Secondary, disabled: page == last)
            .WithButton("Last", prefix + "last", ButtonStyle.Secondary, disabled: page == last);

        return card
            .WithActionRow(turns)
            .Build();
    }

    private static string PageLabel(int page, long count, int size)
    {
        int total = CrabControls.View.PageCount(count, size);
        return total > 1 ? $" · Page {page + 1}/{total}" : "";
    }

    private static string Fit(string header, (string Lace, string Text)[] rows)
    {
        IEnumerable<string> decorated = rows
            .Select(row => $"{row.Lace} {row.Text}".TrimStart());

        string body = string.Join(separator: '\n', decorated);
        string full = $"## {header}\n{body}";
        // Leave room for the notice if storing the viewer's controls fails.
        const int budget = 4000 - 32;

        if (full.Length <= budget)
            return full;

        IEnumerable<string> plain = rows
            .Select(row => row.Text);

        return $"## {header}\n" + string.Join(separator: '\n', plain);
    }

    private static string Time(DateTimeOffset utc) => $"<t:{utc.ToUnixTimeSeconds()}:f>";
}