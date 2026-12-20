using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabRecords
{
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

    /// <summary>Takes a consistent snapshot for the three permanent boards.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Ranked players, officers, and current office data.</returns>
    public async Task<CrabBoards> BoardsAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        IQueryable<CrabBoards.Standing> players = db.CrabPlayers
            .Where(player => player.GuildId == guildId)
            .Select(player => new CrabBoards.Standing
            {
                UserId = player.UserId,
                Count = player.PersonalBest,
                Cp = player.BestCp,
                Sum = player.BestPositionSum,
                Achieved = player.BestAchievedAtUtc,
            });

        CrabBoards.Standing[] bests = await CrabBoards.Register(players)
            .ToArrayAsync(ct);

        CrabTenure open = await db.CrabTenures
            .SingleAsync(term => term.GuildId == guildId && term.EndedAtUtc == null, ct);

        var predecessor = await db.CrabTenures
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

        CrabBoards.Office office = new CrabBoards.Office(
            list[0].Crab,
            open.Sequence,
            open.StartedAtUtc,
            predecessor.HasValue ? new Optional<int>(predecessor.Value) : default,
            time);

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

        var days = await db.CrabEditions
            .Where(row => row.GuildId == guildId && row.Day >= issue.From && row.Day <= issue.Through)
            .OrderBy(row => row.Day)
            .Select(row => row.Proceedings)
            .ToArrayAsync(ct);

        return days
            .Select(GazetteDay.Read)
            .ToArray();
    }
}