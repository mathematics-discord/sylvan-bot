using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    // Release the writer between missed days. A call samples its effective instant inside this same gate.
    public async Task<bool> CloseDayAsync(ulong guildId, CancellationToken ct)
    {
        await _calls.WaitAsync(ct);
        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabSettings? settings = await db.CrabSettings.FindAsync([guildId], ct);
            if (settings?.CommissionedAtUtc is not { } first)
                return false;

            DateOnly day = settings.ClosedThrough?.AddDays(1) ?? GazetteIssue.Day(first);
            if (day >= GazetteIssue.Day(NowUtc()))
                return false;

            DateTimeOffset start = GazetteIssue.Midnight(day);
            DateTimeOffset end = start.AddDays(1);
            GazetteDay.Change[] changes = await SuccessionsAsync(db, guildId, start, end, ct);
            CrabPromotion[] promotions = await db.CrabPromotions
                .AsNoTracking()
                .Where(row => row.GuildId == guildId && row.OccurredAtUtc >= start && row.OccurredAtUtc < end)
                .ToArrayAsync(ct);
            var numbers = promotions
                .Select(row => row.ServiceNumber)
                .Distinct()
                .ToArray();
            var officers = await db.Crabs
                .AsNoTracking()
                .Where(crab => crab.GuildId == guildId && numbers.Contains(crab.ServiceNumber))
                .ToDictionaryAsync(crab => crab.ServiceNumber, ct);

            GazetteDay proceedings = GazetteDay.Close(day, changes, promotions, officers);
            db.CrabEditions.Add(new CrabEdition { GuildId = guildId, Day = day, Proceedings = proceedings.Write() });
            settings.ClosedThrough = day;
            await db.SaveChangesAsync(ct);
            return true;
        }
        finally
        {
            _calls.Release();
        }
    }

    private static Task<GazetteDay.Change[]> SuccessionsAsync(
        BotDbContext db, ulong guildId, DateTimeOffset start, DateTimeOffset end, CancellationToken ct) =>
        db.CrabTenures
            .Where(term => term.GuildId == guildId && term.Sequence > 1 && term.StartedAtUtc >= start && term.StartedAtUtc < end)
            .Join(
                db.CrabTenures,
                term => new { term.GuildId, Sequence = term.Sequence - 1 },
                previous => new { previous.GuildId, previous.Sequence },
                (term, previous) => new GazetteDay.Change(
                    term.Sequence,
                    term.StartedAtUtc,
                    new GazetteDay.Officer(term.Holder, term.IncomingRevision),
                    new GazetteDay.Officer(previous.Holder, term.OutgoingRevision),
                    db.CrabTenures.Any(earlier => earlier.GuildId == guildId && earlier.Holder == term.Holder && earlier.Sequence < term.Sequence)))
            .ToArrayAsync(ct);
}
