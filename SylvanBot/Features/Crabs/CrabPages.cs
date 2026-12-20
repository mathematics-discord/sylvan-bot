using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

internal static class CrabPages
{
    public static string Inspect(CrabRecords.Service service, Func<string, string> icon)
    {
        RankedCrab member = service.Officer;
        Crab crab = member.Crab;
        var attribution = crab.NamedBy.HasValue ? $"Named by <@{crab.NamedBy.Value}> {Time(crab.NamedAtUtc.Value)}" : "Unnamed";
        var sighting = crab.FirstSeenUtc.HasValue ? Time(crab.FirstSeenUtc.Value) : "Not yet sighted";
        return $"{icon(member.Rank.PortraitKey)} **{Identity(member)}** · position {member.Position} · {member.Rank.Cp} CP\n"
            + $"{attribution}\nFirst sighting · {sighting}\nCareer high · {CrabRank.ForGrade(crab.CareerHigh).Title}\n"
            + $"Inspections · {crab.Inspections}\nExpeditions · {crab.Expeditions}\nLargest force · {crab.LargestForce}\n"
            + $"Commands · {crab.Commands} including {crab.GrandFleetCommands} Grand Fleets and {crab.GrandArmadaCommands} Grand Armadas\n"
            + $"Supreme command · {service.Terms} terms totalling {Duration(service.InCommand)}";
    }

    public static string Manifest(CrabManifest manifest, int page, IReadOnlyDictionary<int, Crab> live, Func<string, string> icon)
    {
        var formation = FormationName(manifest.Formation, manifest.Grand);
        var header = $"{formation} · {manifest.Cp} CP · {Time(manifest.DispatchedUtc)} · Page {page + 1}/{(manifest.Rows.Length + 19) / 20}";
        var lines = manifest.Rows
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

    public static string History(CrabRecords.History history, int page, DateTimeOffset now, Func<string, string> icon)
    {
        var header = $"Supreme command · current names shown for past holders · Page {page + 1}/{(history.Latest + 19) / 20}";
        CrabRank rank = CrabRank.ForGrade(10);
        var lines = history.Rows
            .Select(term =>
            {
                var holder = Identity(rank, term.Holder.ServiceNumber, term.Holder.Name.ValueOrDefault);
                var end = term.End.HasValue ? Time(term.End.Value) : "present";
                var duration = Duration((term.End ?? now) - term.Start);
                return (icon(rank.SleeveKey), $"#{term.Sequence} {holder} · term {term.Number} · {Time(term.Start)} – {end} · {duration}");
            })
            .ToArray();
        return Fit(header, lines);
    }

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
        return card.WithActionRow(turns).Build();
    }

    private static string Fit(string header, (string Lace, string Text)[] rows)
    {
        var decorated = rows
            .Select(row => $"{row.Lace} {row.Text}".TrimStart());
        var body = string.Join('\n', decorated);
        var full = $"### {header}\n{body}";
        // Leave room for the notice if storing the viewer's controls fails.
        const int budget = 4000 - 32;
        if (full.Length <= budget)
            return full;

        if (header.Length + 1 + body.Length <= budget)
            return $"{header}\n{body}";

        var plain = rows
            .Select(row => row.Text);
        return header + "\n" + string.Join('\n', plain);
    }

    private static string Time(DateTimeOffset utc) => $"<t:{utc.ToUnixTimeSeconds()}:f>";
}
