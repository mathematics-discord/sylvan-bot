using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    /// <summary>Freezes the oldest outstanding UTC day and advances coverage in the same save.</summary>
    /// <remarks>Calls sample their effective time under the same permit, so no later call can enter a closed day.</remarks>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>True if one day closed. Call again to catch up after releasing the writer.</returns>
    public async Task<bool> CloseDayAsync(ulong guildId, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);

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

            Dictionary<int, Crab> officers = await db.Crabs
                .AsNoTracking()
                .Where(crab => crab.GuildId == guildId && numbers.Contains(crab.ServiceNumber))
                .ToDictionaryAsync(crab => crab.ServiceNumber, ct);

            (Optional<CrabWatch> watch, settings.Watches) = CrabWatch.Close(settings.Watches, day);
            GazetteDay proceedings = GazetteDay.Close(day, changes, promotions, officers, watch);
            db.CrabEditions.Add(new CrabEdition { GuildId = guildId, Day = day, Proceedings = proceedings.Write() });
            settings.ClosedThrough = day;
            await db.SaveChangesAsync(ct);
            return true;
        }
        finally
        {
            _writer.Release();
        }
    }

    /// <summary>Freezes copy for previously unreserved version-one days before sending a new issue.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="issue">The newly due issue, rechecked under the writer.</param>
    /// <param name="days">Ordered closed days for this issue, updated in place.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    public async Task FreezeEditorialsAsync(ulong guildId, GazetteIssue issue, GazetteDay[] days, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

            CrabSettings settings = await db.CrabSettings
                .SingleAsync(row => row.GuildId == guildId, ct);

            CrabPublication state = CrabPublication.Read(settings.Publication);

            if (state.Reserved is not null || state.Next(settings, NowUtc()).ValueOrDefault != issue)
                throw new InvalidOperationException("The due issue changed before editorial selection.");

            foreach (GazetteDay day in days)
            {
                if (day.Version != 1)
                    continue;

                GazetteDay updated = day.WithEditorial();
                CrabEdition edition = new CrabEdition { GuildId = guildId, Day = day.Date, Proceedings = updated.Write() };

                db.Attach(edition)
                    .Property(row => row.Proceedings)
                    .IsModified = true;

                days[day.Date.DayNumber - issue.From.DayNumber] = updated;
            }

            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _writer.Release();
        }
    }

    private static Task<GazetteDay.Change[]> SuccessionsAsync(
        BotDbContext db,
        ulong guildId,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken ct) =>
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
                    db.CrabTenures
                        .Any(earlier => earlier.GuildId == guildId && earlier.Holder == term.Holder && earlier.Sequence < term.Sequence),
                    previous.StartedAtUtc))
            .ToArrayAsync(ct);
}