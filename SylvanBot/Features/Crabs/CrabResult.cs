using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

// Measure the whole result, including the longest possible reunion, before repeating any emoji.
internal sealed record CrabResult(string Text, bool Grand)
{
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

    internal static CrabResult Render(Accepted call, Func<string, string> icon, IReadOnlyDictionary<int, Crab> live, string notice)
    {
        Dispatch dispatch = call.Dispatch;
        CrabScore score = dispatch.Score;
        var caller = $"<@{dispatch.SummonerId}>";
        var closing = Reunion(dispatch.Reunions, live) + Best(call) + notice;

        if (call.Deployment is RankedCrab inspection)
        {
            var line = $"## Service Inspection · {caller} · 1 crab\n{Portrait(inspection.Rank, icon)} {Officer(inspection, live)}";
            return new CrabResult($"{line}\n{score.Cp} CP{closing}", Grand: false);
        }

        Voyage voyage = (Voyage)call.Deployment.Value;
        var title = FormationName(voyage.Formation, voyage.IsGrand);
        var flag = voyage.IsGrand ? "🚩 " : "";
        var heading = $"## {flag}{title} · {caller} · {score.Count} crabs\n"
            + $"**{score.Cp} CP** · Distinction **{Percent(score.Distinction.Value)}**\n"
            + $"In command · {Officer(voyage.Commander, live)}";

        if (score.Count > 67)
            heading += "\nThe chance of calling more than 67 crabs is 1 in 420.";

        Run[] runs = voyage.Manifest
            .GroupBy(member => member.Rank)
            .Select(group => new Run(group.Key, Portrait(group.Key, icon), group.Count()))
            .ToArray();

        var available = CrabBoardText.Limit - heading.Length - closing.Length;
        var crew = Crew(runs, available);

        if (voyage.IsGrand)
        {
            var ceremony = $"\n\n*{Salute(voyage.Formation)}*";

            if (crew.Length + ceremony.Length <= available)
                closing += ceremony;
        }

        return new CrabResult(heading + crew + closing, voyage.IsGrand);
    }

    private static string Officer(RankedCrab member, IReadOnlyDictionary<int, Crab> live)
    {
        Crab officer = member.Crab;
        var identity = Identity(member, live);
        return Current(officer, live) && officer.NamedBy.TryGet(out var user)
            ? $"{identity}\nNamed by <@{user}> <t:{officer.NamedAtUtc.Value.ToUnixTimeSeconds()}:d>"
            : identity;
    }

    private static string Reunion(RankedCrab[] officers, IReadOnlyDictionary<int, Crab> live)
    {
        var names = officers
            .Select(member => Identity(member, live))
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
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"\n{run.Rank.Title} × {run.Count} · {run.Subtotal} CP");

        text.Append("\n\n");

        var portraits = runs
            .Sum(run => run.Length);
        var required = text.Length + portraits;

        for (var i = runs.Length - 1; i >= 0 && required > available; i--)
        {
            Run run = runs[i];

            if (run.Compact.Length >= run.Length)
                continue;

            required -= run.Length - run.Compact.Length;
            runs[i] = run with { Grouped = true };
        }

        // At most eleven lines, even when all 5,000 officers sail. Every reunion still fits in full.
        if (required > available)
        {
            text.Clear();

            foreach (Run run in runs)
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"\n{run.Compact} {run.Rank.Title} · {run.Subtotal} CP");

            return text.ToString();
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

            for (var i = 0; i < Count; i++)
                text.Append(Portrait);
        }
    }
}
