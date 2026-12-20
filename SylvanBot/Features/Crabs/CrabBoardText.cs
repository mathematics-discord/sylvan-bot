using System.Text;
using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

internal static class CrabBoardText
{
    internal const int Limit = 4000;
    internal const string RegisterTitle = "The Expedition Register";
    internal const string OfficeTitle = "Office of the Admiral of the Fleet";
    internal const string ListTitle = "The Navy List";

    internal static string Register(CrabBoards.Standing[] players, bool plain = false)
    {
        if (players.Length == 0)
            return $"## {RegisterTitle}\nThe Admiralty awaits the return of the first expedition.";

        StringBuilder text = new StringBuilder(plain ? RegisterTitle : $"## {RegisterTitle}");

        for (var i = 0; i < players.Length; i++)
        {
            CrabBoards.Standing player = players[i];
            var place = i switch { 0 => "🥇", 1 => "🥈", 2 => "🥉", _ => $"{i + 1}." };
            var noun = player.Count == 1 ? "crab" : "crabs";
            var score = plain ? $"{player.Count} {noun} {player.Cp} CP" : $"**{player.Count}** {noun} · {player.Cp} CP";
            text.Append($"\n{place} <@{player.UserId}> {score}");
        }

        text.Append("\nTies favour higher CP, lower position sum, earlier record, then lower user ID. Known values take precedence.");
        return text.Length > Limit && !plain ? Register(players, plain: true) : text.ToString();
    }

    internal static string Office(CrabBoards.Office office, Func<string, string> icon)
    {
        Crab holder = office.Holder;

        var attribution = holder.NamedBy.TryGet(out var namer)
            ? $" · Named by <@{namer}> <t:{holder.NamedAtUtc.Value.ToUnixTimeSeconds()}:f>"
            : "";

        var predecessor = office.Predecessor.TryGet(out var previous) ? $"Succeeded № {previous:D4}" : "Inaugural appointment";
        var since = office.Appointed.ToUnixTimeSeconds();

        var closing = (office.Sequence % 3) switch
        {
            0 => "The Admiralty wishes to categorically deny rumours of an impending change of leadership.",
            1 => "All correspondence is to be addressed to the holder of the office. Leave the name in pencil.",
            _ => "The flag will remain at the masthead until further notice. Further notice is kept at the foot of the mast.",
        };

        var portrait = icon(CrabRank.ForGrade(10).PortraitKey);

        return $"## {OfficeTitle}\n{portrait} **{Identity(holder)}**{attribution}\n"
            + $"Appointed <t:{since}:f> (<t:{since}:R>) · Term № {office.Time.Terms} · {predecessor}\n\n"
            + $"Lifetime expeditions · {holder.Expeditions}\nCommands · {holder.Commands}\n"
            + $"Grand Fleets commanded · {holder.GrandFleetCommands}\nGrand Armadas commanded · {holder.GrandArmadaCommands}\n"
            + $"Total time in office · {Duration(office.Time.Total)}\nLongest tenure · {Duration(office.Time.Longest)}\n\n*{closing}*";
    }

    internal static string NavyList(RankedCrab[] officers, Func<string, string> icon, bool plain = false)
    {
        StringBuilder text = new StringBuilder(plain ? ListTitle : $"## {ListTitle}");
        text.Append("\nPosition · Officer · Lifetime expeditions");
        var grade = -1;

        foreach (RankedCrab officer in officers)
        {
            CrabRank rank = officer.Rank;

            if (grade != rank.Grade)
            {
                grade = rank.Grade;
                var badge = plain ? "" : icon(rank.SleeveKey);
                var title = $"{badge} {rank.Title}".TrimStart();
                text.Append(plain ? $"\n{title}" : $"\n### {title}");
            }

            var identity = Identity(officer.Crab);
            var count = officer.Crab.Expeditions;
            text.Append(plain ? $"\n{officer.Position}. {identity} {count}" : $"\n{officer.Position}. {identity} · {count}");
        }

        return text.Length > Limit && !plain ? NavyList(officers, icon, plain: true) : text.ToString();
    }

    internal static string Identity(Crab officer) =>
        officer.Name.TryGet(out var name) ? $"{name} (№ {officer.ServiceNumber:D4})" : $"№ {officer.ServiceNumber:D4}";

    private static string Duration(TimeSpan span) =>
        span < TimeSpan.FromMinutes(1) && span > TimeSpan.Zero ? "under a minute" : $"{(long)span.TotalDays}d {span.Hours}h {span.Minutes}m";
}