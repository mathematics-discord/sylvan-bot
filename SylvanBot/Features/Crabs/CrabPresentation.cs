using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;

namespace SylvanBot.Features.Crabs;

internal static class CrabPresentation
{
    internal static string Cooldown(DateTimeOffset retryAt)
    {
        var seconds = retryAt.ToUnixTimeSeconds();

        if (retryAt.Ticks % TimeSpan.TicksPerSecond != 0)
            seconds++;

        return $"You can call upon the crabs again <t:{seconds}:R>.";
    }

    internal static string Identity(CrabRank rank, int number, string? name) =>
        name is null ? $"{rank.Title} Nº {number:D4}" : $"{rank.Title} {name} (Nº {number:D4})";

    internal static string Identity(RankedCrab member) => Identity(member.Rank, member.Crab.ServiceNumber, member.Crab.Name.ValueOrDefault);

    internal static bool Current(Crab officer, IReadOnlyDictionary<int, Crab> live) =>
        live.TryGetValue(officer.ServiceNumber, out Crab? current) && current.NameRevision == officer.NameRevision;

    internal static string Identity(RankedCrab member, IReadOnlyDictionary<int, Crab> live) =>
        Current(member.Crab, live) ? Identity(member) : Identity(member.Rank, member.Crab.ServiceNumber, name: null);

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

    private static string Reason(CrabScore score, CrabScore previous)
    {
        if (score.Count > previous.Count)
            return $"Your previous record was {previous.Count}.";

        if (score.Distinction.TryGet(out var distinction) && score.Distinction != previous.Distinction)
            return previous.Distinction.TryGet(out var old)
                ? $"Higher Distinction wins ({Percent(distinction)} against {Percent(old)})."
                : "A scored expedition beats a count-only record.";

        if (score.Cp > previous.Cp)
            return $"Higher power wins ({score.Cp} against {previous.Cp} CP).";

        if (previous.PositionSum.TryGet(out var sum) && score.PositionSum.Value < sum)
            return $"The lower position sum wins on seniority ({score.PositionSum.Value} against {sum}).";

        return "The earlier achievement wins.";
    }

    internal static string HonourText(
        Honour honour,
        Voyage voyage,
        ulong summoner,
        IReadOnlyDictionary<int, Crab> live,
        Func<string, string> icon)
    {
        if (honour is Honour.Succession change)
        {
            Accession term = voyage.Accession.Value;
            var portrait = icon(CrabRank.ForGrade(10).PortraitKey);
            var verb = change.IsRestoration ? "returns to" : "assumes";

            return $"{portrait} **A change of supreme command**\n{Identity(change.Incoming, live)} {verb} the office of Admiral of the Fleet "
                + $"for term Nº {term.HolderTermNumber}. {Identity(change.Outgoing, live)} stands relieved after {Duration(term.OutgoingDuration)}. "
                + $"Summoned by <@{summoner}>.{Attribution(change.Incoming.Crab, live)}";
        }

        Promotion promotion = (Promotion)honour.Value;
        Crab crab = promotion.After.Crab;
        CrabRank attained = promotion.After.Rank;

        var citation = attained.Grade switch
        {
            3 => "An extra stripe has been authorised.",
            4 => "The wardroom will make room.",
            5 => "A ship and the associated paperwork await.",
            6 => "A broad pennant is to be broken forth.",
            7 => "The flag has been raised. Salutes may commence.",
            8 => "The Admiralty has convened in full dress to record the occasion.",
            _ => "By order of the Admiralty, all ships will dress overall. The minutes will reflect unanimous astonishment.",
        };

        return $"{icon(attained.PortraitKey)} **{attained.Title}** · {Identity(promotion.Before, live)} is promoted to {attained.Title}. "
            + $"{citation}\n{crab.Expeditions} expeditions · {crab.Commands} commands · {crab.Inspections} inspections."
            + Attribution(crab, live);
    }

    internal static IEnumerable<string> Lines(IEnumerable<string> lines)
    {
        StringBuilder message = new StringBuilder();

        foreach (var line in lines)
        {
            if (message.Length + line.Length + 1 > 2000)
            {
                yield return message.ToString();

                message.Clear();
            }

            if (message.Length > 0)
                message.Append('\n');

            message.Append(line);
        }

        if (message.Length > 0)
            yield return message.ToString();
    }

    internal static string Duration(TimeSpan time) => $"{(long)time.TotalDays}d {time.Hours}h {time.Minutes}m {time.Seconds}s";

    private static string Attribution(Crab officer, IReadOnlyDictionary<int, Crab> live) =>
        Current(officer, live) && officer.NamedBy.TryGet(out var namer) ? $" Named by <@{namer}>." : string.Empty;
}