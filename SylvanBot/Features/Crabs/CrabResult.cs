using System.Globalization;
using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

// Measure the whole result, including the longest possible reunion, before repeating any emoji.
internal sealed record CrabResult(string Text, bool Grand)
{
    internal static CrabResult Render(
        Accepted call,
        Func<string, string> icon,
        IReadOnlyDictionary<int, Crab> live,
        string notice,
        CrabBoardMembers? members = null)
    {
        members ??= new CrabBoardMembers(_ => null);
        Dispatch dispatch = call.Dispatch;
        CrabScore score = dispatch.Score;
        string caller = $"<@{dispatch.SummonerId}>";
        string closing = Reunion(dispatch.Reunions, live, members) + Best(call) + notice;

        if (call.Deployment is RankedCrab inspection)
        {
            string line = $"## Service Inspection · {caller} · 1 crab\n{Portrait(inspection.Rank, icon)} {Identity(inspection, live, members)}";
            return new CrabResult($"{line}\n{score.Cp} CP{closing}", Grand: false);
        }

        Voyage voyage = (Voyage)call.Deployment.Value;
        string title = FormationName(voyage.Formation, voyage.IsGrand);
        string flag = voyage.IsGrand ? "🚩 " : "";

        string heading = $"## {flag}{title} · {caller} · {score.Count} crabs\n"
            + $"**{score.Cp} CP** · Distinction **{Percent(score.Distinction.Value)}**\n"
            + $"In command · {Identity(voyage.Commander, live, members)}";

        if (score.Count > 67)
            heading += "\nThe chance of calling more than 67 crabs is 1 in 420.";

        Run[] runs = voyage.Manifest
            .GroupBy(member => member.Rank)
            .Select(group => new Run(group.Key, Portrait(group.Key, icon), group.Count()))
            .ToArray();

        int available = CrabBoardText.Limit - heading.Length - closing.Length;
        string crew = Crew(runs, available);

        if (voyage.IsGrand)
        {
            string ceremony = $"\n\n*{Salute(voyage.Formation)}*";

            if (crew.Length + ceremony.Length <= available)
                closing += ceremony;
        }

        return new CrabResult(heading + crew + closing, voyage.IsGrand);
    }

    internal MessageComponent Build(ActionRowBuilder? control)
    {
        ContainerBuilder card = new ContainerBuilder()
            .WithTextDisplay(Text);

        if (Grand)
            card.WithAccentColor(Color.Gold);

        if (control is not null)
            card.WithActionRow(control);

        return new ComponentBuilderV2(card).Build();
    }

    private static string Reunion(RankedCrab[] officers, IReadOnlyDictionary<int, Crab> live, CrabBoardMembers members)
    {
        string[] names = officers
            .Select(member => Identity(member, live, members))
            .ToArray();

        return names.Length switch
        {
            0 => "",
            1 => $"\n\n{names[0]} has returned.",
            _ => $"\n\n{string.Join(", ", names)} have returned.",
        };
    }

    private static string Portrait(CrabRank rank, Func<string, string> icon) =>
        icon(rank.PortraitKey) is { Length: > 0 } portrait ? portrait : "🦀";

    private static string Salute(Formation formation) => formation switch
    {
        Formation.Ship => "The Admiral has requested the little boat.",
        Formation.Squadron => "The Admiral has requested a second ship from which to admire the first.",
        Formation.TaskGroup => "The task is sealed. The envelope is under armed guard. The guard is inside the envelope.",
        Formation.Flotilla => "The flagship has signalled for room to turn. The coastline has been informed.",
        Formation.Fleet => "By order of the Admiral, every bell in the harbour is to be rung until the sea answers.",
        Formation.Armada => "The Admiralty has ordered the horizon moved back six nautical miles.",
        _ => throw new ArgumentOutOfRangeException(nameof(formation)),
    };

    private static string Crew(Run[] runs, int available)
    {
        StringBuilder text = new StringBuilder("\n");

        foreach (Run run in runs)
            text.Append(CultureInfo.InvariantCulture, $"\n**{run.Rank.Title}** × {run.Count} · {run.Subtotal} CP");

        text.Append("\n\n");

        int portraits = runs
            .Sum(run => run.Length);

        int required = text.Length + portraits;

        for (int i = runs.Length - 1; i >= 0 && required > available; i--)
        {
            Run run = runs[i];

            if (run.Compact.Length >= run.Length)
                continue;

            required -= run.Length - run.Compact.Length;
            runs[i] = run with { Grouped = true };
        }

        // A full Navy needs at most eleven rank totals. Preserve all sixteen possible reunions first.
        if (required > available)
        {
            string totals = text.ToString().TrimEnd();
            text.Clear();

            foreach (Run run in runs)
                text.Append(CultureInfo.InvariantCulture, $"\n{run.Compact}**{run.Rank.Title}** · {run.Subtotal} CP");

            return text.Length <= available ? text.ToString() : totals;
        }

        foreach (Run run in runs)
            run.AppendTo(text);

        return text.ToString();
    }

    private sealed record Run(CrabRank Rank, string Portrait, int Count)
    {
        internal int Length => Portrait.Length * Count;
        internal int Subtotal => Rank.Cp * Count;
        internal bool Grouped { get; init; }
        internal string Compact => $"{Portrait} × {Count} ";

        internal void AppendTo(StringBuilder text)
        {
            if (Grouped)
            {
                text.Append(Compact);
                return;
            }

            for (int i = 0; i < Count; i++)
                text.Append(Portrait);
        }
    }
}