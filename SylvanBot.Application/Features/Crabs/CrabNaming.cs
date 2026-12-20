using System.Text.RegularExpressions;
using SylvanBot.Application.Features.Automod;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>A saved name, one winning AutoMod rule, or a refusal without a sanction.</summary>
public union CrabNaming(Crab, AutomodRule, CrabNaming.Refusal)
{
    /// <summary>Why the submission did not assign a name or select a penalty.</summary>
    public enum Refusal
    {
        /// <summary>The officer, revision, origin, caller, or deadline no longer matches.</summary>
        InvalidOffer,

        /// <summary>The caller already holds the maximum current names in this guild.</summary>
        Quota,

        /// <summary>The screened text fails the name grammar.</summary>
        Format,

        /// <summary>A required read or screening result is unavailable. A retry keeps the original expiry.</summary>
        Inconclusive,
    }

    /// <summary>Screens the untouched input before grammar and prepares a single name assignment without side effects.</summary>
    /// <param name="crab">Unnamed officer from the validated offer.</param>
    /// <param name="userId">Authenticated namer.</param>
    /// <param name="input">Exact text submitted.</param>
    /// <param name="now">UTC attribution time.</param>
    /// <param name="policy">Enabled naming rules and guild exemptions.</param>
    /// <param name="roles">Member roles, absent if unavailable.</param>
    /// <returns>The selected rule, refusal, or proposed officer with a new name revision.</returns>
    public static CrabNaming Decide(
        Crab crab,
        ulong userId,
        string input,
        DateTimeOffset now,
        AutomodConfiguration policy,
        Optional<ulong[]> roles)
    {
        Optional<bool> exempt = IsExempt(policy, crab.GuildId, roles);

        if (!exempt.HasValue)
            return Refusal.Inconclusive;

        if (!exempt.Value)
        {
            AutomodMatchResult result = policy.Matcher.Match(input);

            if (result.Match.TryGet(out AutomodMatch? hit))
                return hit.Rule;

            if (!result.TimedOutRuleIds.IsEmpty)
                return Refusal.Inconclusive;
        }

        if (!ValidName(input))
            return Refusal.Format;

        return crab with
        {
            Name = input,
            NamedBy = userId,
            NamedAtUtc = now,
            NameRevision = checked(crab.NameRevision + 1),
            OfferId = null,
            OfferExpiresUtc = null,
        };
    }

    private static Optional<bool> IsExempt(AutomodConfiguration policy, ulong guildId, Optional<ulong[]> roles)
    {
        if (!policy.Enabled || policy.ExemptRoleIds.Contains(guildId))
            return true;

        if (policy.ExemptRoleIds.IsEmpty)
            return false;

        return roles.HasValue ? new Optional<bool>(policy.ExemptRoleIds.Overlaps(roles.Value)) : default;
    }

    private static bool ValidName(string input) =>
        input.Length is >= 1 and <= 32 && Regex.IsMatch(input, @"\A[A-Za-z]+(?:[ -][A-Za-z]+)*\z", RegexOptions.NonBacktracking);
}