using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Features.Crabs.CrabBoardMembers;

namespace SylvanBot.Features.Crabs;

internal sealed class CrabBoardText(CrabBoards boards, CrabBoardMembers members)
{
    internal const int Limit = 4000;
    internal const string RegisterTitle = "The Expedition Register";
    internal const string UpperTitle = RegisterTitle + " · 1–25";
    internal const string LowerTitle = RegisterTitle + " · 26–50";
    internal const string OfficeTitle = "Office of the Admiral of the Fleet";
    internal const string ListTitle = "The Navy List";

    internal CrabBoardText(CrabBoards boards, DiscordSocketClient client, ulong guild)
        : this(boards, CrabBoardMembers.FromSocket(boards, client, guild)) { }

    internal bool Loading => members.Loading;

    internal string Register(bool lower) => members.Fit(layout =>
    {
        var title = lower ? LowerTitle : UpperTitle;
        StringBuilder text = new StringBuilder($"## {title}");
        var start = lower ? 25 : 0;
        var end = Math.Min(start + 25, boards.Players.Length);

        if (end <= start)
            text.Append(lower
                ? "\nAppointments to the remaining places are invited."
                : "\nThe Admiralty awaits the return of the first expedition.");

        for (var i = start; i < end; i++)
            text.Append(Standing(i + 1, boards.Players[i], layout));

        if (lower)
            text.Append("\n-# Count ties favour higher Distinction (%), then higher CP, lower position sum, earlier achievement, and lower user ID."
                + " Known values beat missing ones (—).");

        return text.ToString();
    });

    private static string Standing(int number, CrabBoards.Standing player, Layout layout)
    {
        var place = number switch { 1 => "🥇", 2 => "🥈", 3 => "🥉", _ => $"{number}." };
        var noun = player.Count == 1 ? "crab" : "crabs";
        var power = player.Cp == 0 ? "—" : $"{player.Cp} CP";
        var distinction = player.Distinction is { } score ? CrabPresentation.Percent(score) : "—";
        var count = layout.Compact ? $"{player.Count} {noun}" : $"**{player.Count} {noun}**";
        return $"\n{place} {layout.Member(player.UserId)} · {count} · {power} · {distinction}";
    }

    internal string Office(Func<string, string> icon) => members.Fit(layout =>
    {
        CrabBoards.Office office = boards.Command;
        Crab holder = office.Holder;

        var attribution = holder.NamedBy.TryGet(out var namer)
            ? $" · Named by {layout.Member(namer)} <t:{holder.NamedAtUtc.Value.ToUnixTimeSeconds()}:f>"
            : "";

        var predecessor = office.Predecessor.TryGet(out var previous) ? $"Succeeded Nº {previous:D4}" : "Inaugural appointment";
        var since = office.Appointed.ToUnixTimeSeconds();

        var closing = (office.Sequence % 3) switch
        {
            0 => "The Admiralty wishes to categorically deny rumours of an impending change of leadership.",
            1 => "All correspondence is to be addressed to the holder of the office. Leave the name in pencil.",
            _ => "The flag will remain at the masthead until further notice. Further notice is kept at the foot of the mast.",
        };

        var portrait = icon(CrabRank.ForGrade(10).PortraitKey);

        return $"## {OfficeTitle}\n{portrait} **{layout.Officer(holder)}**{attribution}\n"
            + $"Appointed <t:{since}:f> (<t:{since}:R>) · Term Nº {office.Time.Terms} · {predecessor}\n\n"
            + $"Lifetime expeditions · {holder.Expeditions}\nCommands · {holder.Commands}\n"
            + $"Grand Ships · {holder.GrandShipCommands}\nGrand Squadrons · {holder.GrandSquadronCommands}\n"
            + $"Grand Task Groups · {holder.GrandTaskGroupCommands}\nGrand Flotillas · {holder.GrandFlotillaCommands}\n"
            + $"Grand Fleets · {holder.GrandFleetCommands}\nGrand Armadas · {holder.GrandArmadaCommands}\n"
            + $"Total time in office · {Duration(office.Time.Total)}\nLongest tenure · {Duration(office.Time.Longest)}\n\n"
            + $"### Officer of the Watch\n{Watch(office, layout)}\n\n*{closing}*";
    });

    private static string Watch(CrabBoards.Office office, Layout layout)
    {
        if (!office.Watch.TryGet(out CrabBoards.Watch? watch))
            return "The watch is vacant.";

        RankedCrab member = watch.Officer;
        var credit = member.Crab.NamedBy.TryGet(out var user) ? $" · Named by {layout.Member(user)}" : "";
        return $"{member.Rank.Title} {layout.Officer(member.Crab)}{credit} · Appointed <t:{watch.Appointed.ToUnixTimeSeconds()}:f>";
    }

    internal string NavyList(Func<string, string> icon) => members.Fit(layout =>
    {
        StringBuilder text = new StringBuilder($"## {ListTitle}\n-# Position · Officer · Effective seniority · Named by");
        var grade = -1;

        foreach (RankedCrab officer in boards.Seniority)
        {
            CrabRank rank = officer.Rank;

            if (grade != rank.Grade)
            {
                grade = rank.Grade;
                var badge = layout.Compact ? "" : icon(rank.SleeveKey);
                var title = $"{badge} {rank.Title}".TrimStart();
                text.Append(layout.Compact ? $"\n{title}" : $"\n### {title}");
            }

            Crab crab = officer.Crab;
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"\n{officer.Position}. {layout.Officer(crab)} · {crab.Seniority}");

            if (crab.NamedBy.TryGet(out var user))
                text.Append(layout.Compact ? $" · {layout.Member(user)}" : $" · named by {layout.Member(user)}");
        }

        return text.ToString();
    });

    private static string Duration(TimeSpan span) =>
        span < TimeSpan.FromMinutes(1) && span > TimeSpan.Zero ? "under a minute" : $"{(long)span.TotalDays}d {span.Hours}h {span.Minutes}m";
}
