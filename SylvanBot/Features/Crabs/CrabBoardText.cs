using System.Globalization;
using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Features.Crabs.CrabPresentation;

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
        : this(boards, CrabBoardMembers.FromSocket(client, guild, boards))
    {
    }

    internal bool Loading => members.Loading;

    internal string Register(bool lower)
    {
        string title = lower ? LowerTitle : UpperTitle;
        StringBuilder text = new StringBuilder($"## {title}");
        int start = lower ? 25 : 0;
        int end = Math.Min(start + 25, boards.Players.Length);

        if (end <= start)
            text.Append(
                lower
                    ? "\nAppointments to the remaining places are invited."
                    : "\nThe Admiralty awaits the return of the first expedition.");

        for (int i = start; i < end; i++)
            text.Append(Standing(i + 1, boards.Players[i]));

        if (lower)
            text.Append(
                "\n-# Ties follow the personal best rules, then lower user ID."
                + " Known values beat missing ones (—).");

        return text.ToString();
    }

    internal string Office(Func<string, string> icon)
    {
        CrabBoards.Office office = boards.Command;
        Crab holder = office.Holder;

        Crab? previous = office.PreviousIdentity.ValueOrDefault;

        string predecessor = office.Predecessor.TryGet(out int number)
            ? $"Succeeded {Officer(number, previous)}{Credit(previous, members)}"
            : "Inaugural appointment";

        long since = office.Appointed.ToUnixTimeSeconds();

        string closing = (office.Sequence % 3) switch
        {
            0 => "The Admiralty wishes to categorically deny rumours of an impending change of leadership.",
            1 => "All correspondence is to be addressed to the holder of the office. Leave the name in pencil.",
            _ => "The flag will remain at the masthead until further notice. Further notice is kept at the foot of the mast.",
        };

        CrabRank rank = CrabRank.ForGrade(10);
        string portrait = icon(rank.PortraitKey);

        return $"## {OfficeTitle}\n{portrait} {Identity(rank, holder.ServiceNumber, holder)}{Credit(holder, members)}\n"
            + $"Appointed <t:{since}:f> (<t:{since}:R>) · Term Nº {office.Time.Terms} · {predecessor}\n\n"
            + $"Lifetime expeditions · {holder.Expeditions}\nCommands · {holder.Commands}\n"
            + $"Grand Ships · {holder.GrandShipCommands}\nGrand Squadrons · {holder.GrandSquadronCommands}\n"
            + $"Grand Task Groups · {holder.GrandTaskGroupCommands}\nGrand Flotillas · {holder.GrandFlotillaCommands}\n"
            + $"Grand Fleets · {holder.GrandFleetCommands}\nGrand Armadas · {holder.GrandArmadaCommands}\n"
            + $"Total time in office · {Duration(office.Time.Total)}\nLongest tenure · {Duration(office.Time.Longest)}\n\n"
            + $"### Officer of the Watch\n{Watch(office, icon)}\n\n*{closing}*";
    }

    internal string[] NavyPages(Func<string, string> icon)
    {
        string full = NavyList(icon);

        if (full.Length <= Limit)
            return [full];

        // Seventeen full-width rows and all eleven possible lace headings fit, even with 20-digit snowflakes.
        return boards.Seniority
            .Chunk(17)
            .Select(page => NavyList(icon, page))
            .ToArray();
    }

    internal string NavyList(Func<string, string> icon, RankedCrab[]? page = null)
    {
        StringBuilder text = new StringBuilder($"## {ListTitle}\n-# Position · Officer · Effective seniority · Named by");
        int grade = -1;

        foreach (RankedCrab officer in page ?? boards.Seniority)
        {
            CrabRank rank = officer.Rank;

            if (grade != rank.Grade)
            {
                grade = rank.Grade;
                string title = $"{icon(rank.SleeveKey)} **{rank.Title}**".TrimStart();
                text.Append($"\n### {title}");
            }

            Crab crab = officer.Crab;

            text.Append(
                CultureInfo.InvariantCulture,
                $"\n{officer.Position}. {Officer(crab.ServiceNumber, crab)} · {crab.Seniority}{Credit(crab, members)}");
        }

        return text.ToString();
    }

    private static string Duration(TimeSpan span) =>
        span < TimeSpan.FromMinutes(1) && span > TimeSpan.Zero ? "under a minute" : $"{(long)span.TotalDays}d {span.Hours}h {span.Minutes}m";

    private string Standing(int number, CrabBoards.Standing player)
    {
        string place = number switch { 1 => "🥇", 2 => "🥈", 3 => "🥉", _ => $"{number}." };
        string noun = player.Count == 1 ? "crab" : "crabs";
        string power = player.Cp == 0 ? "—" : $"{player.Cp} CP";
        string distinction = player.Distinction is { } score ? Percent(score) : "—";
        string count = $"**{player.Count} {noun}**";
        return $"\n{place} {members.Profile(player.UserId)} · {count} · {power} · {distinction}";
    }

    private string Watch(CrabBoards.Office office, Func<string, string> icon)
    {
        if (!office.Watch.TryGet(out CrabBoards.Watch? watch))
            return "The watch is vacant.";

        RankedCrab member = watch.Officer;

        return $"{icon(member.Rank.SleeveKey)} {Identity(member)}{Credit(member.Crab, members)} · Appointed <t:{watch.Appointed.ToUnixTimeSeconds()
        }:f>";
    }
}