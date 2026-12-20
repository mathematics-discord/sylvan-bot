using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed class CrabRecords(IDbContextFactory<BotDbContext> contexts, TimeProvider clock)
{
    public async Task<Optional<Service>> InspectAsync(ulong guildId, int number, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        Optional<Navy> current = await ReadNavyAsync(db, guildId, ct);
        if (!current.TryGet(out Navy? navy))
            return default;

        var terms = await db.CrabTenures
            .Where(term => term.GuildId == guildId && term.Holder == number)
            .Select(term => new { term.StartedAtUtc, term.EndedAtUtc })
            .ToArrayAsync(ct);
        DateTimeOffset now = clock.GetUtcNow();
        var ticks = terms
            .Sum(term => ((term.EndedAtUtc ?? now) - term.StartedAtUtc).Ticks);
        return new Service(navy.ByServiceNumber(number), terms.Length, TimeSpan.FromTicks(ticks));
    }

    public async Task<RankedCrab[]> NamedAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        Optional<Navy> current = await ReadNavyAsync(db, guildId, ct);
        if (!current.TryGet(out Navy? navy))
            return [];

        return Enumerable.Range(1, Navy.Size)
            .Select(navy.AtPosition)
            .Where(row => row.Crab.StoredNamer == userId)
            .Take(CrabOffer.Limit)
            .ToArray();
    }

    public async Task<bool> CanOfferAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        var total = await db.Crabs
            .CountAsync(c => c.GuildId == guildId && c.StoredNamer == userId, ct);
        return total < CrabOffer.Limit;
    }

    public async Task<IReadOnlyDictionary<int, Crab>> OfficersAsync(ulong guildId, int[] numbers, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        return await db.Crabs
            .AsNoTracking()
            .Where(crab => crab.GuildId == guildId && numbers.Contains(crab.ServiceNumber))
            .ToDictionaryAsync(crab => crab.ServiceNumber, ct);
    }

    public async Task<History> HistoryAsync(ulong guildId, long latest, int page, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (latest == 0)
            latest = await db.CrabTenures
                .Where(term => term.GuildId == guildId)
                .MaxAsync(term => (long?)term.Sequence, ct) ?? 0;

        Term[] rows = await db.CrabTenures
            .Where(term => term.GuildId == guildId && term.Sequence <= latest)
            .OrderByDescending(term => term.Sequence)
            .Skip(checked(page * 20))
            .Take(20)
            .Join(
                db.Crabs.AsNoTracking(),
                term => new { term.GuildId, ServiceNumber = term.Holder },
                crab => new { crab.GuildId, crab.ServiceNumber },
                (term, crab) => new Term(
                    term.Sequence,
                    crab,
                    term.StartedAtUtc,
                    term.EndedAtUtc,
                    db.CrabTenures.LongCount(t => t.GuildId == guildId && t.Holder == term.Holder && t.Sequence <= term.Sequence)))
            .ToArrayAsync(ct);

        return new History(latest, rows);
    }

    public async Task<Optional<Statistics>> StatisticsAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var totals = await db.Crabs
            .Where(crab => crab.GuildId == guildId)
            .GroupBy(crab => crab.GuildId)
            .Select(group => new
            {
                Population = group.Count(),
                Named = group.Count(crab => crab.StoredNamer != null),
                Inspections = group.Sum(crab => crab.Inspections),
                Expeditions = group.Sum(crab => crab.Commands),
                Fleet = group.Sum(crab => crab.GrandFleetCommands),
                Armada = group.Sum(crab => crab.GrandArmadaCommands),
            })
            .SingleOrDefaultAsync(ct);
        if (totals is null)
            return default;

        var terms = await db.CrabTenures
            .Where(term => term.GuildId == guildId)
            .GroupBy(term => term.GuildId)
            .Select(group => new
            {
                Count = group.LongCount(),
                Holders = group
                    .Select(term => term.Holder)
                    .Distinct()
                    .Count(),
            })
            .SingleAsync(ct);
        return new Statistics(
            totals.Population,
            totals.Named,
            totals.Inspections,
            totals.Expeditions,
            totals.Fleet,
            totals.Armada,
            terms.Count - 1,
            terms.Holders);
    }

    private static async Task<Optional<Navy>> ReadNavyAsync(BotDbContext db, ulong guildId, CancellationToken ct)
    {
        var holder = await db.CrabTenures
            .Where(term => term.GuildId == guildId && term.EndedAtUtc == null)
            .Select(term => (int?)term.Holder)
            .SingleOrDefaultAsync(ct);
        if (!holder.HasValue)
            return default;

        Crab[] personnel = await db.Crabs
            .AsNoTracking()
            .Where(crab => crab.GuildId == guildId)
            .ToArrayAsync(ct);
        return Navy.Reconstruct(guildId, personnel, holder.Value);
    }

    public sealed record Service(RankedCrab Officer, int Terms, TimeSpan InCommand);

    public sealed record Term(long Sequence, Crab Holder, DateTimeOffset Start, DateTimeOffset? End, long Number);

    public sealed record History(long Latest, Term[] Rows);

    public sealed record Statistics(int Population, int Named, long Inspections, long Expeditions, long Fleet, long Armada, long Successions, int Holders);
}
