using System.Globalization;
using System.Text;
using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

internal static class CrabPresentation
{
    internal const string Call = "You have called upon the crabs.";
    internal const string Heading = "### 🦀 Crab Leaderboard";

    internal static string Cooldown(DateTimeOffset retryAt)
    {
        // Discord timestamps have whole-second precision. Never advertise an early retry.
        var timestamp = (long)Math.Ceiling((retryAt - DateTimeOffset.UnixEpoch).TotalSeconds);
        return $"You can call upon the crabs again <t:{timestamp}:R>.";
    }

    internal static IEnumerable<string> Messages(int count)
    {
        var first = Math.Min(count, CrabGame.FirstMessageLimit);
        var answer = count == 1 ? "1 crab has" : $"{count} crabs have";
        yield return $"{Call} {answer} answered:\n{Crabs(first)}";

        var remaining = count - first;

        if (remaining == 0)
            yield break;

        var noun = remaining == 1 ? "crab" : "crabs";
        var odds = remaining == 1 ? "an additional crab" : "additional crabs";
        const int perMessage = 900; // Two UTF-16 code units per crab, plus room for the text.

        yield return $"Hold on... there's... there's yet more {noun}:\n{Crabs(Math.Min(remaining, perMessage))}\n"
            + $"The probability of receiving {odds} was 1 in {CrabGame.Odds}.";

        for (remaining -= perMessage; remaining > 0; remaining -= perMessage)
            yield return Crabs(Math.Min(remaining, perMessage));
    }

    internal static string Leaderboard(CrabGame.Standing[] rows)
    {
        if (rows.Length == 0)
            return Heading + "\nNo crabs have answered yet.";

        StringBuilder text = new StringBuilder(Heading);

        for (var i = 0; i < Math.Min(rows.Length, CrabGame.Places); i++)
        {
            CrabGame.Standing row = rows[i];

            var tied = (i > 0 && rows[i - 1].Best == row.Best)
                || (i + 1 < rows.Length && rows[i + 1].Best == row.Best);

            var fraction = tied ? $".{(int)(row.Roll * 100):D2}" : "";
            var noun = row.Best == 1 && !tied ? "crab" : "crabs";
            text.Append(CultureInfo.InvariantCulture, $"\n{i + 1}. <@{row.UserId}> — {row.Best}{fraction} {noun}");
        }

        return text.ToString();
    }

    private static string Crabs(int count) => string.Concat(Enumerable.Repeat("🦀", count));
}