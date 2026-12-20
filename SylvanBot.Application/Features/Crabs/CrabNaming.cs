using System.Text.RegularExpressions;
using SylvanBot.Application.Features.Automod;

namespace SylvanBot.Application.Features.Crabs;

public union CrabNaming(Crab, AutomodRule, CrabNaming.Refusal)
{
    public enum Refusal
    {
        InvalidOffer,
        Quota,
        Format,
        Inconclusive,
    }

    public static CrabNaming Decide(
        Crab crab,
        ulong userId,
        string input,
        DateTimeOffset now,
        AutomodConfiguration policy,
        Optional<ulong[]> roles)
    {
        var everyone = policy.ExemptRoleIds.Contains(crab.GuildId);
        if (policy.Enabled && !everyone)
        {
            if (!policy.ExemptRoleIds.IsEmpty && !roles.HasValue)
                return Refusal.Inconclusive;

            var exempt = roles.HasValue && policy.ExemptRoleIds.Overlaps(roles.Value);
            if (!exempt)
            {
                AutomodMatchResult result = policy.Matcher.Match(input);
                if (result.Match.TryGet(out AutomodMatch? hit))
                    return hit.Rule;

                if (!result.TimedOutRuleIds.IsEmpty)
                    return Refusal.Inconclusive;
            }
        }

        if (!ValidName(input))
            return Refusal.Format;

        return crab with { Name = input, NamedBy = userId, NamedAtUtc = now, NameRevision = checked(crab.NameRevision + 1) };
    }

    private static bool ValidName(string input) =>
        input.Length is >= 1 and <= 32 && Regex.IsMatch(input, @"\A[A-Za-z]+(?:[ -][A-Za-z]+)*\z", RegexOptions.NonBacktracking);
}
