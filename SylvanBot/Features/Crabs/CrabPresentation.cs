using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;

namespace SylvanBot.Features.Crabs;

internal static class CrabPresentation
{
    internal const string Call = "You have called upon the crabs.";

    internal static string Cooldown(DateTimeOffset retryAt)
    {
        var seconds = retryAt.ToUnixTimeSeconds();

        if (retryAt.Ticks % TimeSpan.TicksPerSecond != 0)
            seconds++;

        return $"You can call upon the crabs again <t:{seconds}:R>.";
    }

    internal static string Identity(CrabRank rank, int number, string? name) =>
        name is null ? $"{rank.Title} № {number:D4}" : $"{rank.Title} {name} (№ {number:D4})";

    internal static string Identity(RankedCrab member) => Identity(member.Rank, member.Crab.ServiceNumber, member.Crab.Name.ValueOrDefault);

    internal static bool Current(Crab officer, IReadOnlyDictionary<int, Crab> live) =>
        live.TryGetValue(officer.ServiceNumber, out Crab? current) && current.NameRevision == officer.NameRevision;

    internal static string Identity(RankedCrab member, IReadOnlyDictionary<int, Crab> live) =>
        Current(member.Crab, live) ? Identity(member) : Identity(member.Rank, member.Crab.ServiceNumber, name: null);

    internal static string FormationName(Formation formation, bool grand) =>
        (grand ? "Grand " : "") + (formation == Formation.TaskGroup ? "Task Group" : formation.ToString());

    internal static IEnumerable<string> Messages(Accepted call, Func<string, string> icon, IReadOnlyDictionary<int, Crab> live, string notice)
    {
        var count = call.Dispatch.Score.Count;
        var answer = count == 1 ? "1 crab has" : $"{count} crabs have";

        (RankedCrab[] crew, var detail) = call.Deployment switch
        {
            RankedCrab inspection => (new[] { inspection }, $"Service Inspection · {Identity(inspection, live)}"),
            Voyage voyage => (voyage.Manifest, $"{FormationName(voyage.Formation, voyage.IsGrand)} · In command: {Identity(voyage.Commander, live)}"),
        };

        // Even 67 animated midshipman portraits and the report fit in a 4,000-character text display.
        const int batchSize = 67;

        IEnumerable<string[]> batches = crew
            .Select(member => Portrait(member.Rank, icon))
            .Chunk(batchSize);

        var batch = 0;

        foreach (var portraits in batches)
        {
            var crabs = string.Concat(portraits);

            if (batch == 0)
                yield return $"<@{call.Dispatch.SummonerId}> {Call} {answer} answered:\n{crabs}\n{detail} · {call.Dispatch.Score.Cp} CP{notice}";
            else if (batch == 1)
            {
                var reveal = count == batchSize + 1 ? "there's one more crab" : "there are yet more crabs";
                yield return $"Hold on... there's... {reveal}:\n{crabs}\nThe chance of calling more than 67 crabs was 1 in 420.";
            }
            else
                yield return crabs;

            batch++;
        }
    }

    internal static string Best(Accepted result)
    {
        if (!result.PreviousBest.TryGet(out CrabScore? previous))
            return string.Empty;

        CrabScore score = result.Dispatch.Score;

        var bySeniority = previous.Count == score.Count
            && previous.Cp == score.Cp
            && previous.PositionSum.HasValue
            && score.PositionSum.Value < previous.PositionSum.Value;

        var explanation = bySeniority
            ? $" The lower position sum wins on seniority ({score.PositionSum.Value} against {previous.PositionSum.Value})."
            : $" Previously {previous.Count} at {previous.Cp} CP.";

        var noun = score.Count == 1 ? "crab" : "crabs";
        return $"New personal best for <@{result.Dispatch.SummonerId}>! {score.Count} {noun} at {score.Cp} CP.{explanation}";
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
                + $"for term № {term.HolderTermNumber}. {Identity(change.Outgoing, live)} stands relieved after {Duration(term.OutgoingDuration)}. "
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

    private static string Portrait(CrabRank rank, Func<string, string> icon)
    {
        var portrait = icon(rank.PortraitKey);
        return string.IsNullOrEmpty(portrait) ? $"[{rank.Title}]" : portrait;
    }
}