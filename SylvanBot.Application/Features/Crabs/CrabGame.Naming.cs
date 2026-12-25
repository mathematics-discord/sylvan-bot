using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Features.Automod;
using SylvanBot.Application.Infrastructure.Data;
using static SylvanBot.Application.Features.Crabs.CrabNaming;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    /// <summary>Rechecks a consumed offer and screens the original submission before saving a valid name.</summary>
    /// <param name="offer">Offer already claimed atomically by the caller.</param>
    /// <param name="summonerId">Authenticated submitter.</param>
    /// <param name="input">Unmodified modal input.</param>
    /// <param name="roles">Current member roles, absent if unavailable.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>
    /// The saved officer, a rule for one enforcement attempt, or a refusal. Only format and inconclusive reads permit a
    /// fresh control.
    /// </returns>
    public async Task<CrabNaming> NameAsync(CrabOffer offer, ulong summonerId, string input, Optional<ulong[]> roles, CancellationToken ct)
    {
        bool writeStarted = false;
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

            CrabSettings? settings = await db.CrabSettings.FindAsync([offer.GuildId], ct);

            if (settings?.CommissionedAtUtc is null || !offer.Allows(settings.GuildId, settings.GameplayChannel, summonerId, clock.GetUtcNow()))
                return Refusal.InvalidOffer;

            (Navy navy, _) = await LoadNavyAsync(db, offer.GuildId, ct);
            Crab crab = navy.Find(offer.ServiceNumber);

            if (!offer.MatchesReservation(crab))
                return Refusal.InvalidOffer;

            if (!navy.CanName(summonerId))
                return Refusal.Quota;

            AutomodConfiguration policy = await NamingPolicyAsync(db, offer.GuildId, ct);
            DateTimeOffset now = NowUtc();

            if (now >= offer.ExpiresUtc)
                return Refusal.InvalidOffer;

            CrabNaming verdict = Decide(crab, summonerId, input, now, policy, roles);

            if (verdict is not Crab named)
                return verdict;

            GazetteClose.BeforeChange(settings, navy, now);
            Navy updated = navy.AssignName(named, _draws.Next);
            TrackPersonnel(db, commissioning: false, updated, updated.ChangesSince(navy));
            settings.Watches = CrabWatch.Appoint(named);

            writeStarted = true;
            await db.SaveChangesAsync(ct);
            await CommitNameAsync(snapshot, named, ct);
            Refresh(offer.GuildId);
            return named;
        }
        catch (Exception ex) when (!writeStarted && ex is DbException or TimeoutException or FormatException)
        {
            // A failed read is retryable. Never reissue an offer after an uncertain write.
            return Refusal.Inconclusive;
        }
        finally
        {
            _writer.Release();
        }
    }

    /// <summary>Clears a current name and its attribution, advances the revision, and schedules redaction.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="number">Permanent service number from 1 to 5,000.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>True after removal is saved. Discord edits may still be pending.</returns>
    public async Task<bool> ClearNameAsync(ulong guildId, int number, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

            Crab? crab = await db.Crabs
                .AsNoTracking()
                .SingleOrDefaultAsync(c => c.GuildId == guildId && c.ServiceNumber == number, ct);

            if (crab is null || !crab.Name.HasValue)
                return false;

            Crab cleared = crab with { Name = default, NamedBy = default, NamedAtUtc = default, NameRevision = checked(crab.NameRevision + 1) };

            db.Attach(cleared)
                .OriginalValues.SetValues(crab);

            await db.SaveChangesAsync(ct);
            Refresh(guildId);
            return true;
        }
        finally
        {
            _writer.Release();
        }
    }

    private static async Task<AutomodConfiguration> NamingPolicyAsync(BotDbContext db, ulong guildId, CancellationToken ct)
    {
        bool enabled = await db.TicketConfigurations
            .AnyAsync(row => row.GuildId == guildId && row.Enabled, ct);

        if (!enabled)
            return AutomodConfiguration.Empty;

        AutomodRule[] rules = await db.AutomodRules
            .AsNoTracking()
            .Where(rule => rule.GuildId == guildId && !rule.Disabled)
            .Where(rule => rule.Action == AutomodAction.Ban || rule.Action == AutomodAction.Mute)
            .ToArrayAsync(ct);

        AutomodAction[] disabled = await db.AutomodSettings
            .Where(row => row.GuildId == guildId && !row.Enabled)
            .Select(row => row.Action)
            .ToArrayAsync(ct);

        bool allDisabled = rules
            .All(rule => disabled.Contains(rule.Action));

        if (allDisabled)
            return AutomodConfiguration.Empty;

        ulong[] exemptions = await db.AutomodExemptRoles
            .Where(role => role.GuildId == guildId)
            .Select(role => role.RoleId)
            .ToArrayAsync(ct);

        return new AutomodConfiguration(rules, exemptions, disabled);
    }

    private async Task CommitNameAsync(IDbContextTransaction transaction, Crab named, CancellationToken ct)
    {
        try
        {
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (MayHaveCommitted(error))
        {
            // A revision can only advance once under this writer. Never retry the name or draw another donor.
            Refresh(named.GuildId);
            using CancellationTokenSource timeout = new CancellationTokenSource(VerificationTimeout);
            await using BotDbContext check = await contexts.CreateDbContextAsync(timeout.Token);
            Crab? stored = await check.Crabs.FindAsync([named.GuildId, named.ServiceNumber], timeout.Token);

            if (stored?.NameRevision != named.NameRevision || stored.NamedBy != named.NamedBy)
                throw;
        }
    }
}