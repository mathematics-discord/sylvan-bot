using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Reads guild-scoped service records and consistent board snapshots without taking the game writer.</summary>
/// <param name="contexts">Creates independent contexts for reads.</param>
/// <param name="clock">Dates open tenures after the snapshot has been established.</param>
public sealed partial class CrabRecords(IDbContextFactory<BotDbContext> contexts, TimeProvider clock)
{
    /// <summary>Finds a possible staff destination, leaving Discord access checks to the sender.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>The enabled tickets channel if separate from gameplay and the boards, otherwise no destination.</returns>
    public async Task<Optional<ulong>> StaffDestinationAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        var destination = await db.TicketConfigurations
            .Where(row => row.GuildId == guildId && row.Enabled)
            .Join(
                db.CrabSettings,
                config => config.GuildId,
                settings => settings.GuildId,
                (config, settings) => new
                {
                    config.DestinationChannelId, Gameplay = settings.GameplayChannelId ?? settings.ChannelId, settings.BoardChannelId,
                })
            .Where(row => row.DestinationChannelId != row.Gameplay && row.DestinationChannelId != row.BoardChannelId)
            .Select(row => row.DestinationChannelId)
            .SingleOrDefaultAsync(ct);

        return destination is > 0 ? new Optional<ulong>(destination.Value) : default;
    }

    /// <summary>Reads current rank and service in command from one snapshot.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="number">Permanent service number from 1 to 5,000.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>The officer’s record, absent when there is no such commissioned officer.</returns>
    public async Task<Optional<Service>> InspectAsync(ulong guildId, int number, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        Optional<RankedCrab> current = await OfficerAsync(db, guildId, number, ct);

        if (!current.TryGet(out RankedCrab? officer))
            return default;

        ServiceTime time = await TimeInOfficeAsync(db, guildId, number, clock.GetUtcNow(), longest: false, ct);
        return new Service(officer, time.Terms, time.Total);
    }

    /// <summary>Resolves current standing for a name announcement using only the open tenure.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="number">Permanent service number from 1 to 5,000.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>The ranked officer, absent without a matching officer and open command.</returns>
    public async Task<Optional<RankedCrab>> OfficerAsync(ulong guildId, int number, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        return await OfficerAsync(db, guildId, number, ct);
    }

    /// <summary>Lists the officers currently named by a member in seniority order.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="userId">Member credited with each name.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Current named officers, empty before commissioning or when no names remain.</returns>
    public async Task<RankedCrab[]> NamedAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        Optional<Navy> current = await ReadNavyAsync(db, guildId, ct);

        if (!current.TryGet(out Navy? navy))
            return [];

        return Enumerable.Range(start: 1, Navy.Size)
            .Select(navy.AtPosition)
            .Where(row => row.Crab.StoredNamer == userId)
            .Take(CrabOffer.Limit)
            .ToArray();
    }

    /// <summary>Checks available naming capacity before offering a button.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="userId">Caller of the inspection.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>True if below quota. Submission checks again under the writer.</returns>
    public async Task<bool> CanOfferAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        var total = await db.Crabs
            .CountAsync(c => c.GuildId == guildId && c.StoredNamer == userId, ct);

        return total < CrabOffer.Limit;
    }

    /// <summary>Fetches current revisions for one guild so stale names can be withheld.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="numbers">Service numbers referenced by the pending display.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Existing officers keyed by permanent service number.</returns>
    public async Task<IReadOnlyDictionary<int, Crab>> OfficersAsync(ulong guildId, int[] numbers, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.Crabs
            .AsNoTracking()
            .Where(crab => crab.GuildId == guildId && numbers.Contains(crab.ServiceNumber))
            .ToDictionaryAsync(crab => crab.ServiceNumber, ct);
    }

    /// <summary>Reads one page of appointments with current names and per-holder term counts.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="latest">Highest appointment to include, or zero to establish the first page’s cutoff.</param>
    /// <param name="page">Zero-based page, newest appointments first.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>The fixed cutoff and up to twenty terms. Subsequent pages can reflect a new name or end time.</returns>
    public async Task<History> HistoryAsync(ulong guildId, long latest, int page, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        if (latest == 0)
            latest = await db.CrabTenures
                    .Where(term => term.GuildId == guildId)
                    .MaxAsync(term => (long?)term.Sequence, ct)
                ?? 0;

        Term[] rows = await db.CrabTenures
            .Where(term => term.GuildId == guildId && term.Sequence <= latest)
            .OrderByDescending(term => term.Sequence)
            .Skip(checked(page * 20))
            .Take(20)
            .Join(
                db.Crabs
                    .AsNoTracking(),
                term => new { term.GuildId, ServiceNumber = term.Holder },
                crab => new { crab.GuildId, crab.ServiceNumber },
                (term, crab) => new Term(
                    term.Sequence,
                    crab,
                    term.StartedAtUtc,
                    term.EndedAtUtc,
                    db.CrabTenures
                        .LongCount(t => t.GuildId == guildId && t.Holder == term.Holder && t.Sequence <= term.Sequence)))
            .ToArrayAsync(ct);

        return new History(latest, rows);
    }

    /// <summary>Aggregates service and command history from the same snapshot.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Guild totals, absent before commissioning.</returns>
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

    private static async Task<Optional<RankedCrab>> OfficerAsync(BotDbContext db, ulong guildId, int number, CancellationToken ct)
    {
        // The open holder wins a tie even against an officer with earlier permanent precedence.
        IQueryable<Crab> officers = db.Crabs
            .AsNoTracking()
            .Where(crab => crab.GuildId == guildId);

        var standing = await officers
            .Where(crab => crab.ServiceNumber == number)
            .Join(
                db.CrabTenures
                    .Where(term => term.EndedAtUtc == null),
                crab => crab.GuildId,
                term => term.GuildId,
                (crab, term) => new { Crab = crab, term.Holder })
            .Select(row => new
            {
                row.Crab,
                IsIncumbent = row.Holder == number,
                Ahead = officers
                    .Count(peer => peer.Expeditions > row.Crab.Expeditions
                        || (peer.Expeditions == row.Crab.Expeditions
                            && (peer.ServiceNumber == row.Holder || peer.TiePosition < row.Crab.TiePosition))),
            })
            .SingleOrDefaultAsync(ct);

        if (standing is null)
            return default;

        var position = standing.IsIncumbent ? 1 : standing.Ahead + 1;
        return new RankedCrab(standing.Crab, position);
    }

    private static async Task<ServiceTime> TimeInOfficeAsync(
        BotDbContext db,
        ulong guildId,
        int number,
        DateTimeOffset now,
        bool longest,
        CancellationToken ct)
    {
        return await db.CrabTenures
                .Where(term => term.GuildId == guildId && term.Holder == number)
                .GroupBy(term => term.Holder)
                .Select(group => new ServiceTime(
                    group.Count(),
                    EF.Functions.Sum(group.Select(term => (term.EndedAtUtc ?? now) - term.StartedAtUtc)) ?? TimeSpan.Zero,
                    longest ? group.Max(term => (term.EndedAtUtc ?? now) - term.StartedAtUtc) : TimeSpan.Zero))
                .SingleOrDefaultAsync(ct)
            ?? new ServiceTime(Terms: 0, TimeSpan.Zero, TimeSpan.Zero);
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

    /// <summary>An officer’s private service record.</summary>
    /// <param name="Officer">Rank and personnel data at inspection time.</param>
    /// <param name="Terms">Number of appointments including any open term.</param>
    /// <param name="InCommand">Total duration across all terms.</param>
    public sealed record Service(RankedCrab Officer, int Terms, TimeSpan InCommand);

    /// <summary>Lifetime command service sampled at a single instant.</summary>
    /// <param name="Terms">Number of appointments.</param>
    /// <param name="Total">Combined tenure duration.</param>
    /// <param name="Longest">Longest term, zero when the caller did not request it.</param>
    public sealed record ServiceTime(int Terms, TimeSpan Total, TimeSpan Longest);

    /// <summary>One appointment in a guild’s history of supreme command.</summary>
    /// <param name="AppointmentSequence">Ordinal among all appointments in this guild, including inauguration.</param>
    /// <param name="Holder">Officer with their current name.</param>
    /// <param name="Start">UTC appointment instant.</param>
    /// <param name="End">UTC relief instant, absent whilst serving.</param>
    /// <param name="HolderTermNumber">Ordinal among this officer’s own terms up to and including this appointment.</param>
    public sealed record Term(long AppointmentSequence, Crab Holder, DateTimeOffset Start, DateTimeOffset? End, long HolderTermNumber);

    /// <summary>A page of appointments bounded by the first history request.</summary>
    /// <param name="LatestAppointment">Last included sequence, zero for an empty Navy.</param>
    /// <param name="Rows">Terms in descending appointment order.</param>
    public sealed record History(long LatestAppointment, Term[] Rows);

    /// <summary>Guild service totals across the Navy’s lifetime.</summary>
    /// <param name="Population">Commissioned officers.</param>
    /// <param name="Named">Officers with current names.</param>
    /// <param name="Inspections">Solo inspections.</param>
    /// <param name="Expeditions">Voyages counted once by command.</param>
    /// <param name="Fleet">Grand Fleets commanded.</param>
    /// <param name="Armada">Grand Armadas commanded.</param>
    /// <param name="Successions">Changes of command after inauguration.</param>
    /// <param name="Holders">Different officers ever appointed.</param>
    public sealed record Statistics(
        int Population,
        int Named,
        long Inspections,
        long Expeditions,
        long Fleet,
        long Armada,
        long Successions,
        int Holders);
}