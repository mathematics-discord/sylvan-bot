using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabRecords
{
    /// <summary>Returns detached Gazette choices for reconciliation by the single publisher.</summary>
    public async Task<GazetteSubscriber[]> SubscribersAsync(ulong guild, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.GazetteSubscribers
            .AsNoTracking()
            .Where(row => row.GuildId == guild)
            .OrderBy(row => row.UserId)
            .ToArrayAsync(ct);
    }

    /// <summary>Discovers Navies requiring scheduled maintenance, including idle guilds.</summary>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Guild IDs with a commissioning time.</returns>
    public async Task<ulong[]> CommissionedAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.CrabSettings
            .Where(settings => settings.CommissionedAtUtc != null)
            .Select(settings => settings.GuildId)
            .ToArrayAsync(ct);
    }

    /// <summary>Reads the destinations, close boundary, and publication checkpoint for one pass.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Detached settings, absent before commissioning.</returns>
    public async Task<Optional<CrabSettings>> SettingsAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        CrabSettings? settings = await db.CrabSettings.FindAsync([guildId], ct);
        return settings?.CommissionedAtUtc is null ? default : new Optional<CrabSettings>(settings);
    }

    /// <summary>Takes a consistent snapshot for the permanent boards.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Ranked players, officers, and current office data.</returns>
    public async Task<CrabBoards> BoardsAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        CrabBoards.Standing[] bests = await CrabBoards.Register(Standings(db, guildId))
            .ToArrayAsync(ct);

        CrabTenure open = await db.CrabTenures
            .SingleAsync(term => term.GuildId == guildId && term.EndedAtUtc == null, ct);

        int? predecessor = await db.CrabTenures
            .Where(term => term.GuildId == guildId && term.Sequence == open.Sequence - 1)
            .Select(term => (int?)term.Holder)
            .SingleOrDefaultAsync(ct);

        Crab[] personnel = await db.Crabs
            .AsNoTracking()
            .Where(crab => crab.GuildId == guildId)
            .ToArrayAsync(ct);

        Navy navy = Navy.Reconstruct(guildId, personnel, open.Holder);

        RankedCrab[] list = Enumerable.Range(start: 1, count: 50)
            .Select(navy.AtPosition)
            .ToArray();

        ServiceTime time = await TimeInOfficeAsync(db, guildId, open.Holder, clock.GetUtcNow(), longest: true, ct);

        string? watches = await db.CrabSettings
            .Where(settings => settings.GuildId == guildId)
            .Select(settings => settings.Watches)
            .SingleAsync(ct);

        Optional<CrabBoards.Watch> watch = default;

        if (CrabWatch.Current(watches).TryGet(out CrabWatch? appointment))
            watch = new CrabBoards.Watch(navy.ByServiceNumber(appointment.Officer.Number), appointment.AppointedAtUtc);

        Optional<Crab> previous = default;

        if (predecessor is { } number && navy.Find(number).NameRevision == open.OutgoingRevision)
            previous = navy.Find(number);

        CrabBoards.Office office = new CrabBoards.Office(
            list[0].Crab,
            open.Sequence,
            open.StartedAtUtc,
            predecessor.HasValue ? new Optional<int>(predecessor.Value) : default,
            time,
            watch,
            previous);

        return new CrabBoards(bests, list, office);
    }

    /// <summary>Reads retained days for publication or repair in reporting order.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="issue">Inclusive range and identity of the paper.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Closed days in ascending date order. Rendering requires complete coverage.</returns>
    public async Task<GazetteDay[]> ProceedingsAsync(ulong guildId, GazetteIssue issue, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        string[] days = await db.CrabEditions
            .Where(row => row.GuildId == guildId && row.Day >= issue.From && row.Day <= issue.Through)
            .OrderBy(row => row.Day)
            .Select(row => row.Proceedings)
            .ToArrayAsync(ct);

        return days
            .Select(GazetteDay.Read)
            .ToArray();
    }

    internal static IQueryable<CrabBoards.Standing> Standings(BotDbContext db, ulong guildId) =>
        db.CrabPlayers
            .Where(player => player.GuildId == guildId)
            .Select(player => new CrabBoards.Standing
            {
                UserId = player.UserId,
                Count = player.PersonalBest,
                Cp = player.BestCp,
                Distinction = player.BestDistinction,
                Sum = player.BestPositionSum,
                Achieved = player.BestAchievedAtUtc,
            });
}