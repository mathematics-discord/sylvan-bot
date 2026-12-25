using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;

namespace SylvanBot.Features.Crabs;

internal static class CrabPresentation
{
    internal static string Cooldown(DateTimeOffset retryAt)
    {
        long seconds = retryAt.ToUnixTimeSeconds();

        if (retryAt.Ticks % TimeSpan.TicksPerSecond != 0)
            seconds++;

        return $"You can call upon the crabs again <t:{seconds}:R>.";
    }

    internal static string Number(int number) => FormattableString.Invariant($"Nº{number:D4}");

    internal static string Officer(int number, Crab? officer) =>
        officer is not null && officer.Name.TryGet(out string? name) ? $"*{name}* ({Number(number)})" : Number(number);

    internal static string Identity(CrabRank rank, int number, Crab? officer) => $"**{rank.Title}** {Officer(number, officer)}";

    internal static string Identity(RankedCrab member) => Identity(member.Rank, member.Crab.ServiceNumber, member.Crab);

    internal static bool Current(Crab officer, IReadOnlyDictionary<int, Crab> live) =>
        Resolve(officer.ServiceNumber, officer.NameRevision, live) is not null;

    internal static Crab? Resolve(int number, long? revision, IReadOnlyDictionary<int, Crab> live) =>
        live.TryGetValue(number, out Crab? current) && current.NameRevision == revision ? current : null;

    internal static string Credit(Crab? officer, CrabBoardMembers members, HashSet<ulong>? notify = null)
    {
        if (officer is null || !officer.Name.HasValue || !officer.NamedBy.TryGet(out ulong namer))
            return "";

        bool mention = namer != Proclamation.Sylvan && notify?.Add(namer) == true;
        return " · " + (mention ? $"<@{namer}>" : members.Namer(namer));
    }

    internal static string Identity(
        RankedCrab member,
        IReadOnlyDictionary<int, Crab> live,
        CrabBoardMembers members,
        HashSet<ulong>? notify = null)
    {
        Crab? officer = Resolve(member.Crab.ServiceNumber, member.Crab.NameRevision, live);
        return Identity(member.Rank, member.Crab.ServiceNumber, officer) + Credit(officer, members, notify);
    }

    internal static string FormationName(Formation formation, bool grand) =>
        (grand ? "Grand " : "") + (formation == Formation.TaskGroup ? "Task Group" : formation.ToString());

    internal static string Percent(int distinction) =>
        FormattableString.Invariant($"{distinction / 2000m:0.####}%");

    internal static string Best(Accepted result)
    {
        if (!result.PreviousBest.TryGet(out CrabScore? previous))
            return "";

        CrabScore score = result.Dispatch.Score;
        return $"\n\n🏆 **New personal best!** {Reason(score, previous)}";
    }

    internal static string HonourText(
        Honour honour,
        Voyage voyage,
        ulong summoner,
        IReadOnlyDictionary<int, Crab> live,
        Func<string, string> icon,
        CrabBoardMembers? members = null,
        HashSet<ulong>? notify = null)
    {
        members ??= new CrabBoardMembers(_ => null);

        if (honour is Honour.Succession change)
        {
            Accession term = voyage.Accession.Value;
            string portrait = icon(CrabRank.ForGrade(10).PortraitKey);
            string verb = change.IsRestoration ? "returns to" : "assumes";

            return $"{portrait} **A change of supreme command**\n{Identity(change.Incoming, live, members, notify)} {verb} "
                + $"the office of **Admiral of the Fleet** for term Nº {term.HolderTermNumber}. "
                + $"{Identity(change.Outgoing, live, members)} stands relieved after {Duration(term.OutgoingDuration)}. "
                + $"Summoned by {members.Profile(summoner)}.";
        }

        Promotion promotion = (Promotion)honour.Value;
        Crab crab = promotion.After.Crab;
        CrabRank attained = promotion.After.Rank;

        string citation = attained.Grade switch
        {
            3 => "An extra stripe has been authorised.",
            4 => "The wardroom will make room.",
            5 => "A ship and the associated paperwork await.",
            6 => "A broad pennant is to be broken forth.",
            7 => "The flag has been raised. Salutes may commence.",
            8 => "The Admiralty has convened in full dress to record the occasion.",
            _ => "By order of the Admiralty, all ships will dress overall. The minutes will reflect unanimous astonishment.",
        };

        return $"{icon(attained.PortraitKey)} **{attained.Title}** · {Identity(promotion.Before, live, members, notify)} "
            + $"is promoted to **{attained.Title}**. "
            + $"{citation}\n{crab.Expeditions} expeditions · {crab.Commands} commands · {crab.Inspections} inspections.";
    }

    internal static IEnumerable<Notice> Honours(
        Honour[] batch,
        Voyage voyage,
        ulong summoner,
        IReadOnlyDictionary<int, Crab> live,
        Func<string, string> icon,
        CrabBoardMembers members)
    {
        StringBuilder message = new StringBuilder();
        HashSet<ulong> users = [];

        foreach (Honour honour in batch)
        {
            HashSet<ulong> recipients = [];
            string citation = HonourText(honour, voyage, summoner, live, icon, members, recipients);

            if (message.Length + citation.Length + 1 > 2000)
            {
                yield return new Notice(message.ToString(), [.. users]);

                message.Clear();
                users.Clear();
            }

            if (message.Length > 0)
                message.Append('\n');

            message.Append(citation);
            users.UnionWith(recipients);
        }

        if (message.Length > 0)
            yield return new Notice(message.ToString(), [.. users]);
    }

    internal static string Duration(TimeSpan time) => $"{(long)time.TotalDays}d {time.Hours}h {time.Minutes}m {time.Seconds}s";

    private static string Reason(CrabScore score, CrabScore previous)
    {
        if (score.Count > previous.Count)
            return $"Your previous record was {previous.Count}.";

        if (score.Distinction.TryGet(out int distinction) && score.Distinction != previous.Distinction)
            return previous.Distinction.TryGet(out int old)
                ? $"Higher Distinction wins ({Percent(distinction)} against {Percent(old)})."
                : "A scored expedition beats a count-only record.";

        if (score.Cp > previous.Cp)
            return $"Higher power wins ({score.Cp} against {previous.Cp} CP).";

        if (previous.PositionSum.TryGet(out int sum) && score.PositionSum.Value < sum)
            return "Your crew wins on seniority.";

        return "The earlier achievement wins.";
    }

    internal sealed record Notice(string Text, ulong[] Users);
}