using System.Globalization;
using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

// Every entry has the same index after a restart or redaction. Only its displayed identity can change.
internal sealed class GazettePress
{
    // Longest configured lace including a trailing space.
    private const int InsigniaWidth = 46;
    private const int UserLimit = 100;

    private readonly GazetteIssue _issue;
    private readonly Func<string, string> _icon;
    private readonly Entry[] _entries;

    internal GazettePress(GazettePaper paper, IReadOnlyDictionary<int, Crab> live, CrabBoardMembers members, Func<string, string> icon)
    {
        _issue = paper.Issue;
        _icon = icon;
        _entries = Proceedings(paper, live, members).ToArray();
    }

    private enum Priority
    {
        Promotion,
        Accession,
        Watch,
    }

    internal GazettePaper.Page[] Paginate()
    {
        // A promotion takes precedence over a command change and then the watch, even when it appears later in print.
        Dictionary<int, ulong> assignments = Enumerable.Range(start: 0, _entries.Length)
            .Where(i => _entries[i].User.HasValue)
            .OrderBy(i => _entries[i].Priority)
            .DistinctBy(i => _entries[i].User)
            .ToDictionary(i => i, i => _entries[i].User!.Value);

        List<GazettePaper.Page> pages = [];
        List<GazettePaper.Credit> credits = [];
        string masthead = Masthead(int.MaxValue, int.MaxValue, ulong.MaxValue);
        int budget = CrabBoardText.Limit - masthead.Length - (InsigniaWidth - _icon("crab_seal").Length) - GazetteText.Printer.Length - 2;
        int space = budget;
        string heading = string.Empty;

        for (int i = 0; i < _entries.Length; i++)
        {
            Entry entry = _entries[i];
            bool notifying = assignments.TryGetValue(i, out ulong user);

            if (entry.Width(heading) > space || (notifying && credits.Count == UserLimit))
            {
                pages.Add(new GazettePaper.Page(i, [.. credits]));
                credits.Clear();
                space = budget;
                heading = "";
            }

            space -= entry.Width(heading);

            if (space < 0)
                throw new InvalidDataException("A Gazette entry exceeds the text budget.");

            heading = entry.Heading;

            if (notifying)
                credits.Add(new GazettePaper.Credit(i, user));
        }

        pages.Add(new GazettePaper.Page(_entries.Length, [.. credits]));
        return [.. pages];
    }

    internal Notice Render(GazettePaper.Page[] pages, int part, bool announce, ulong? role)
    {
        GazettePaper.Page page = pages[part];
        int start = part == 0 ? 0 : pages[part - 1].End;
        bool last = part == pages.Length - 1;
        StringBuilder text = new StringBuilder(Masthead(part + 1, pages.Length, announce && last ? role : null));
        List<ulong> users = [];
        string heading = "";

        for (int i = start; i < page.End; i++)
        {
            Entry entry = _entries[i];
            AppendHeading(text, entry, heading, _icon);
            heading = entry.Heading;

            bool notify = entry.CanNotify(page, i, announce);

            if (notify)
                users.Add(entry.User!.Value);

            text.Append('\n')
                .Append(notify ? entry.Announcement : entry.Text);
        }

        if (last)
            text.Append($"\n\n{GazetteText.Printer}");

        if (text.Length > CrabBoardText.Limit || users.Count > UserLimit)
            throw new InvalidDataException("The reserved Gazette page no longer fits.");

        return new Notice(text.ToString(), [.. users]);
    }

    internal string Supplement()
    {
        StringBuilder text = new StringBuilder($"{GazetteText.Title}\n{GazetteText.Masthead(_issue)}");
        string heading = "";

        foreach (Entry entry in _entries)
        {
            AppendHeading(text, entry, heading, _ => "");

            text.Append('\n')
                .Append(entry.Text);

            heading = entry.Heading;
        }

        return $"{text}\n\n{GazetteText.Printer}";
    }

    private static void AppendHeading(StringBuilder text, Entry entry, string previous, Func<string, string> icon)
    {
        if (entry.Heading.Length == 0 || string.Equals(entry.Heading, previous, StringComparison.Ordinal))
            return;

        string lace = entry.Insignia is null ? "" : icon(entry.Insignia);
        text.Append("\n\n### ");

        if (lace.Length > 0)
            text.Append(lace).Append(' ');

        text.Append(entry.Heading);
    }

    private static IEnumerable<Entry> Proceedings(GazettePaper paper, IReadOnlyDictionary<int, Crab> live, CrabBoardMembers members)
    {
        GazetteDay news = paper.Proceedings;
        yield return new Entry("", $"\n{Lead(paper)}");

        const string command = "**Admiral of the Fleet** · Changes of supreme command";
        CrabRank admiral = CrabRank.ForGrade(10);

        foreach (GazetteDay.Change change in news.Changes)
        {
            Crab? incoming = Resolve(change.Incoming.Number, change.Incoming.Revision, live);
            Crab? outgoing = Resolve(change.Outgoing.Number, change.Outgoing.Revision, live);
            string time = change.Start.UtcDateTime.ToString("d MMM yyyy HH:mm:ss", CultureInfo.InvariantCulture);
            string verb = change.Restoration ? "returned to office, succeeding" : "succeeded";
            string before = $"{time} — {Officer(change.Incoming.Number, incoming)}";
            string after = $" {verb} {Officer(change.Outgoing.Number, outgoing)}{Credit(outgoing, members)}.";
            yield return Credited(command, admiral.SleeveKey, before, incoming, after, members, Priority.Accession, Reserve(outgoing, members));
        }

        if (news.Changes.Length != 0)
            yield return new Entry("", news.Editorial!);

        GazetteClose.Figures figures = paper.Period;

        yield return new Entry(
            "Dockyard figures",
            $"Inspections · {figures.Inspections} · Expeditions · {figures.Expeditions}\n"
            + $"Grand Fleets · {figures.GrandFleets} · Grand Armadas · {figures.GrandArmadas}");

        yield return Watch(paper, live, members);

        foreach (GazetteDay.Grade grade in news.Grades)
        {
            CrabRank rank = CrabRank.ForGrade(grade.Rank);
            string title = $"Promoted to **{rank.Title}**";

            for (int i = 0; i < grade.Officers.Length; i++)
            {
                GazetteDay.Officer officer = grade.Officers[i];
                Crab? named = Resolve(officer.Number, officer.Revision, live);
                string citation = i == grade.Officers.Length - 1 ? $"\n*{GazetteCopy.Citation(paper.Issue, grade.Rank)}*" : "";
                yield return Credited(title, rank.SleeveKey, Officer(officer.Number, named), named, citation, members, Priority.Promotion);
            }
        }

        if (string.Equals(news.Editorial, GazetteDay.NoNetChange, StringComparison.Ordinal))
            yield return new Entry("Correction", "*The notice of departure stands. It is the forwarding address that should be disregarded.*");
    }

    private static string Lead(GazettePaper paper)
    {
        int changes = paper.Proceedings.Changes.Length;

        string introduction = paper.Founder is { } founder
            ? $"At commissioning, {Number(founder)} took office as the first **Admiral of the Fleet**. "
            : "";

        return introduction
            + changes switch
            {
                0 => paper.Proceedings.Editorial!,
                1 => "The flag has changed hands. The stationery has been amended accordingly.",
                _ => $"The flag has changed hands {changes} times. The printer has been asked to keep the type standing.",
            };
    }

    private static Entry Watch(GazettePaper paper, IReadOnlyDictionary<int, Crab> live, CrabBoardMembers members)
    {
        const string heading = "Officer of the Watch";

        if (paper.Proceedings.Watch is not { } watch)
            return new Entry(heading, "The watch is vacant.");

        CrabRank rank = CrabRank.ForGrade(paper.WatchGrade!.Value);
        Crab? officer = Resolve(watch.Officer.Number, watch.Officer.Revision, live);
        string appointment = watch.AppointedAtUtc.UtcDateTime.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture);

        return Credited(
            heading,
            rank.SleeveKey,
            Identity(rank, watch.Officer.Number, officer),
            officer,
            $" · appointed {appointment} UTC",
            members,
            Priority.Watch);
    }

    private static Entry Credited(
        string heading,
        string lace,
        string before,
        Crab? officer,
        string after,
        CrabBoardMembers members,
        Priority priority,
        int extra = 0)
    {
        string text = before + Credit(officer, members) + after;

        if (officer is null || !officer.NamedBy.TryGet(out ulong user) || user == Proclamation.Sylvan)
            return new Entry(heading, text, lace, Extra: extra);

        return new Entry(heading, text, lace, before + $" · <@{user}>" + after, user, priority, extra + Reserve(officer, members));
    }

    // A later cache hit, account rename, or restoration of artwork must fit the original page breaks.
    private static int Reserve(Crab? officer, CrabBoardMembers members) =>
        officer is not null && officer.NamedBy.TryGet(out ulong id) && id != Proclamation.Sylvan
            ? CrabBoardMembers.MaxLabelWidth - members.Profile(id).Length
            : 0;

    private string Masthead(int part, int count, ulong? role)
    {
        string seal = _icon("crab_seal");
        string header = $"## {(seal.Length == 0 ? "" : seal + " ")}{GazetteText.Title}\n{GazetteText.Masthead(_issue)}";

        if (count > 1)
            header += $"\n-# Part {part} of {count}";

        if (role.HasValue)
            header += $"\nCirculation · <@&{role}>";

        return header;
    }

    private sealed record Entry(
        string Heading,
        string Text,
        string? Insignia = null,
        string? Announcement = null,
        ulong? User = null,
        Priority Priority = Priority.Promotion,
        int Extra = 0)
    {
        internal bool CanNotify(GazettePaper.Page page, int index, bool announce) =>
            announce && User.HasValue && Array.Exists(page.Credits, credit => credit.Entry == index && credit.User == User);

        internal int Width(string previous)
        {
            int header = string.Equals(Heading, previous, StringComparison.Ordinal) ? 0 : 6 + Heading.Length + (Insignia is null ? 0 : InsigniaWidth);
            return header + 1 + Text.Length + Extra;
        }
    }
}