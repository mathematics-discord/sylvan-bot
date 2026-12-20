using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>A durable Gazette subscription or an outstanding request to leave, independent of gameplay.</summary>
/// <param name="GuildId">The guild in which the role is granted.</param>
/// <param name="UserId">Member who receives the paper.</param>
/// <param name="Subscribed">False while Discord still needs to confirm removal.</param>
/// <param name="Revision">Identifies the most recent button choice during concurrent role work.</param>
/// <param name="AppliedRoleId">Last confirmed grant. Replacing the role invalidates all grants in one step.</param>
/// <param name="Absent">A confirmed departure suspends grants until the member returns.</param>
[Table("crab_gazette_subscribers")]
[PrimaryKey(nameof(GuildId), nameof(UserId))]
public sealed record GazetteSubscriber(
    ulong GuildId,
    ulong UserId,
    bool Subscribed,
    long Revision,
    ulong? AppliedRoleId,
    bool Absent)
{
    /// <summary>Even a repeated click requests confirmation against current Discord membership.</summary>
    public static GazetteSubscriber Request(ulong guild, ulong user, bool subscribe, long previousRevision) =>
        new GazetteSubscriber(guild, user, subscribe, checked(previousRevision + 1), AppliedRoleId: null, Absent: false);

    /// <summary>Checks whether the serial publisher must reconcile this choice before a new issue.</summary>
    public bool Pending(ulong roleId) => !Absent && (!Subscribed || AppliedRoleId != roleId);

    /// <summary>Only a verified manual grant can insert a new row. Existing choices require the exact observed revision.</summary>
    public bool CanRecord(Optional<GazetteSubscriber> current, bool holdsRole) =>
        current.TryGet(out GazetteSubscriber? saved) ? saved == this : Revision == 0 && holdsRole;

    /// <summary>
    /// Applies an authoritative observation to this exact revision. Only a verified removal of a confirmed grant
    /// on the same role can override a subscription. A departure leaves the choice intact.
    /// </summary>
    public Optional<GazetteSubscriber> Observe(ulong roleId, bool present, bool holdsRole, bool externalRemoval)
    {
        if (!present)
            return this with { Absent = true, AppliedRoleId = null };

        if (!Subscribed)
            return holdsRole ? this with { Absent = false } : default(Optional<GazetteSubscriber>);

        if (externalRemoval && !holdsRole && AppliedRoleId == roleId)
            return default;

        // A provisional manual grant becomes a durable subscription on its first positive observation.
        return this with { Absent = false, AppliedRoleId = holdsRole ? roleId : null, Revision = Math.Max(1, Revision) };
    }
}
