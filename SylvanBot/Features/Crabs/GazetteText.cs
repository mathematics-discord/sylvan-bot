using System.Globalization;
using System.Text;
using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

// The daily renderer remains available for redacting confirmed legacy copies during cutover.
internal sealed record GazetteText(string Text, string? Supplement)
{
    internal const string Title = "THE ADMIRALTY GAZETTE";
    internal const string Printer = "Printed by order of the Admiralty. Errors and omissions are the responsibility of the previous administration.";
    private const string Notice = "The complete register of proceedings is attached as a supplement.";
    private const string Quiet = "All appointments remain in force. The Admiralty is investigating.";

    internal static string FileName(GazetteIssue issue) => string.Create(
        CultureInfo.InvariantCulture,
        $"Supplement-to-the-Admiralty-Gazette-{issue.Published:yyyy-MM-dd}.txt");

    internal static GazetteText Render(
        GazetteIssue issue,
        GazetteDay[] days,
        IReadOnlyDictionary<int, Crab> live,
        Func<string, string> icon,
        ulong? roleId = null,
        CrabBoardMembers? members = null)
    {
        if (days.Length != (issue.Through.DayNumber - issue.From.DayNumber) + 1)
            throw new InvalidDataException("Incomplete Gazette coverage.");

        members ??= new CrabBoardMembers(_ => null);
        List<Section> sections = [];

        for (int i = 0; i < days.Length; i++)
        {
            GazetteDay day = days[i];

            if (day.Date != issue.From.AddDays(i))
                throw new InvalidDataException("Gazette days out of order.");

            if (days.Length > 1)
                sections.Add(new Section(Rank: 0, $"PROCEEDINGS OF {Date(day.Date)} UTC", "", "", Number: 0));

            sections.AddRange(Proceedings(issue, day, live, members));
        }

        string masthead = Masthead(issue);
        string header = $"## {Badge(icon("crab_seal"))}{Title}\n{masthead}";

        if (roleId is { } role)
            header += $"\nCirculation · <@&{role}>";

        string full = Print(header, sections, icon, plain: false);

        if (full.Length <= CrabBoardText.Limit)
            return new GazetteText(full, Supplement: null);

        string supplement = Print($"{Title}\n{masthead}", sections, _ => "", plain: true);
        GazetteDay[] unchangedDays = Array.FindAll(days, day => string.Equals(day.Editorial, GazetteDay.NoNetChange, StringComparison.Ordinal));
        string latest = Watch(days[^1], live, members);
        string summary = Summary(header, sections, icon, unchangedDays, latest);
        return new GazetteText(summary, supplement);
    }

    internal static string Masthead(GazetteIssue issue, bool legacy = false)
    {
        string published = issue.Published.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture);

        if (issue.StartUtc is { } start && issue.EndUtc is { } end)
            return $"**Nº {issue.Number:D4} · {issue.Edition}** · {published}\n**Price Threepence and a Ha'penny**\n"
                + $"-# Proceedings in UTC · [{Instant(start)}, {Instant(end)})";

        string dates = issue.From == issue.Through ? Date(issue.From) : $"{Date(issue.From)} – {Date(issue.Through)}";
        string number = legacy ? "No." : "Nº";
        return $"{published} · {number} {issue.Number:D4} · Price One Penny\nPublished by Authority • Proceedings of {dates}, UTC";
    }

    private static string Instant(DateTimeOffset time) => time.UtcDateTime.ToString("d MMM yyyy HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture);

    private static string Date(DateOnly day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    private static string Badge(string icon) => icon.Length == 0 ? "" : icon + " ";

    private static string Watch(GazetteDay day, IReadOnlyDictionary<int, Crab> live, CrabBoardMembers members)
    {
        if (day.Version < 3)
            return "";

        if (day.Watch is not { } watch)
            return "The watch is vacant.";

        string time = watch.AppointedAtUtc.UtcDateTime.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture);
        return $"Officer of the Watch · {Identity(watch.Officer, live, members)} · appointed {time} UTC";
    }

    private static IEnumerable<Section> Proceedings(GazetteIssue issue, GazetteDay day, IReadOnlyDictionary<int, Crab> live, CrabBoardMembers members)
    {
        if (day.Changes.Length > 0)
            yield return CommandChanges(issue, day, live, members);
        else if (day.Version != 1 || day.Grades.Length == 0)
        {
            string remark = day.Version == 1 ? Quiet : day.EditorialFor(issue.Published);
            yield return new Section(Rank: 0, "", remark, remark, Number: 0);
        }

        string watch = Watch(day, live, members);

        if (watch.Length > 0)
            yield return new Section(Rank: 0, "", watch, watch, Number: 0);

        foreach (GazetteDay.Grade grade in day.Grades)
        {
            string[] names = grade.Officers
                .Select(officer => Identity(officer, live, members))
                .ToArray();

            string title = CrabRank.ForGrade(grade.Rank).Title.ToUpperInvariant();
            string body = GazetteCopy.Appointments(issue, grade.Rank, names);
            yield return new Section(grade.Rank, title, body, Count(grade.Rank, names.Length), names.Length);
        }
    }

    private static Section CommandChanges(GazetteIssue issue, GazetteDay day, IReadOnlyDictionary<int, Crab> live, CrabBoardMembers members)
    {
        int count = day.Changes.Length;

        IEnumerable<string> changes = day.Changes
            .Select(change =>
            {
                string verb = change.Restoration ? "returned to office, succeeding" : "succeeded";

                return $"{change.Start.UtcDateTime:HH:mm} — {Identity(change.Incoming, live, members)} {verb} {
                    Identity(change.Outgoing, live, members)}.";
            });

        string remark = day.Version == 1 ? GazetteCopy.LegacySuccession(issue, count) : day.EditorialFor(issue.Published);
        string body = string.Join(separator: '\n', changes) + (day.Version == 1 ? "\n\n" : "\n") + remark;
        string summary = Count(rank: 10, count);

        if (day.Version != 1)
            summary += "\n" + remark;

        return new Section(Rank: 10, "CHANGES OF SUPREME COMMAND", body, summary, count);
    }

    private static string Identity(GazetteDay.Officer officer, IReadOnlyDictionary<int, Crab> live, CrabBoardMembers members)
    {
        Crab? crab = CrabPresentation.Resolve(officer.Number, officer.Revision, live);
        return CrabPresentation.Officer(officer.Number, crab) + CrabPresentation.Credit(crab, members);
    }

    private static string Count(int rank, int count)
    {
        string noun = rank == 10 ? "change" : "appointment";
        return $"{count} {noun}{(count == 1 ? "" : "s")}.";
    }

    private static string Print(string header, IEnumerable<Section> sections, Func<string, string> icon, bool plain)
    {
        StringBuilder text = new StringBuilder(header);

        foreach (Section section in sections)
        {
            text.Append("\n\n");

            if (section.Heading.Length > 0)
            {
                string lace = section.Rank == 0 ? "" : Badge(icon(CrabRank.ForGrade(section.Rank).SleeveKey));

                if (!plain)
                    text.Append("### ");

                text.Append(lace)
                    .Append(section.Heading);

                if (section.Body.Length > 0)
                    text.Append('\n');
            }

            text.Append(section.Body);
        }

        return $"{text}\n\n{Printer}";
    }

    private static string Summary(
        string header,
        List<Section> sections,
        Func<string, string> icon,
        GazetteDay[] unchangedDays,
        string latest)
    {
        Section[] compact = sections
            .Select(section => section with { Body = section.Summary })
            .ToArray();

        string masthead = $"{header}\n{Notice}";
        int space = CrabBoardText.Limit - Print(masthead, compact, icon, plain: false).Length;

        if (space < 0 || unchangedDays.Length > 1)
        {
            if (latest.Length > 0)
                masthead += $"\n{latest}";

            return Totals(masthead, sections, icon, unchangedDays);
        }

        IOrderedEnumerable<int> priority = Enumerable.Range(start: 0, sections.Count)
            .OrderByDescending(i => sections[i].Rank);

        foreach (int i in priority)
        {
            int cost = sections[i].Body.Length - compact[i].Body.Length;

            if (cost > space)
                continue;

            compact[i] = sections[i];
            space -= cost;
        }

        return Print(masthead, compact, icon, plain: false);
    }

    private static string Totals(string masthead, List<Section> sections, Func<string, string> icon, GazetteDay[] unchangedDays)
    {
        Section[] totals = sections
            .Where(section => section.Rank > 0)
            .GroupBy(section => section.Rank)
            .OrderByDescending(group => group.Key)
            .Select(group => group.First() with { Body = Count(group.Key, group.Sum(section => section.Number)) })
            .ToArray();

        if (totals.Length == 0)
            return $"{masthead}\n\n{sections.First(section => section.Body.Length > 0).Body}\n\n{Printer}";

        if (unchangedDays.Length == 0)
            return Print(masthead, totals, icon, plain: false);

        // Supreme command is the first section. Keep one verdict visible even in a very long catch-up.
        string changes = totals[0].Body;

        IEnumerable<string> dates = unchangedDays
            .Select(day => Date(day.Date));

        totals[0] = totals[0] with { Body = $"{changes}\n{string.Join(", ", dates)} UTC\n{GazetteDay.NoNetChange}" };
        string dated = Print(masthead, totals, icon, plain: false);

        if (dated.Length <= CrabBoardText.Limit)
            return dated;

        string count = $"Days with the same opening and closing holder · {unchangedDays.Length}";
        totals[0] = totals[0] with { Body = $"{changes}\n{count}\n{GazetteDay.NoNetChange}" };
        return Print(masthead, totals, icon, plain: false);
    }

    private sealed record Section(int Rank, string Heading, string Body, string Summary, int Number);
}