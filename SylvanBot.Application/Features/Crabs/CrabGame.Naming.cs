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
    public async Task<CrabNaming> NameAsync(CrabOffer offer, ulong summonerId, string input, Optional<ulong[]> roles, CancellationToken ct)
    {
        var reading = true;
        await _calls.WaitAsync(ct);
        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            Crab? crab = await db.Crabs
                .AsNoTracking()
                .SingleOrDefaultAsync(c => c.GuildId == offer.GuildId && c.ServiceNumber == offer.ServiceNumber, ct);
            CrabSettings? settings = await db.CrabSettings.FindAsync([offer.GuildId], ct);
            if (crab is null || !offer.IsCurrent(crab, settings, summonerId, clock.GetUtcNow()))
                return Refusal.InvalidOffer;

            var names = await db.Crabs
                .CountAsync(c => c.GuildId == offer.GuildId && c.StoredNamer == summonerId, ct);
            if (names >= CrabOffer.Limit)
                return Refusal.Quota;

            AutomodConfiguration policy = await NamingPolicyAsync(db, offer.GuildId, ct);
            DateTimeOffset now = NowUtc();
            if (now >= offer.ExpiresUtc)
                return Refusal.InvalidOffer;

            reading = false;
            CrabNaming verdict = Decide(crab, summonerId, input, now, policy, roles);
            if (verdict is Crab named)
            {
                db.Attach(named).OriginalValues.SetValues(crab);
                await db.SaveChangesAsync(ct);
                await snapshot.CommitAsync(ct);
            }

            return verdict;
        }
        catch (Exception ex) when (reading && ex is (DbException or TimeoutException or FormatException))
        {
            // A failed read is retryable. Never reissue an offer after an uncertain write.
            return Refusal.Inconclusive;
        }
        finally
        {
            _calls.Release();
        }
    }

    public async Task<bool> ClearNameAsync(ulong guildId, int number, CancellationToken ct)
    {
        await _calls.WaitAsync(ct);
        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            Crab? crab = await db.Crabs
                .AsNoTracking()
                .SingleOrDefaultAsync(c => c.GuildId == guildId && c.ServiceNumber == number, ct);

            if (crab is null || !crab.Name.HasValue)
                return false;

            Crab cleared = crab with { Name = default, NamedBy = default, NamedAtUtc = default, NameRevision = checked(crab.NameRevision + 1) };
            db.Attach(cleared).OriginalValues.SetValues(crab);
            await db.SaveChangesAsync(ct);
            return true;
        }
        finally
        {
            _calls.Release();
        }
    }

    private static async Task<AutomodConfiguration> NamingPolicyAsync(BotDbContext db, ulong guildId, CancellationToken ct)
    {
        var enabled = await db.TicketConfigurations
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
        if (rules.All(rule => disabled.Contains(rule.Action)))
            return AutomodConfiguration.Empty;

        ulong[] exemptions = await db.AutomodExemptRoles
            .Where(role => role.GuildId == guildId)
            .Select(role => role.RoleId)
            .ToArrayAsync(ct);

        return new AutomodConfiguration(rules, exemptions, disabled);
    }
}
