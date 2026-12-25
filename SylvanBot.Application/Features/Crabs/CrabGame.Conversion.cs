using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    /// <summary>
    /// Runs after schema migration and before gateway admission. Each guild has its own commit boundary.
    /// A restart skips completed conversions even when another guild failed.
    /// </summary>
    /// <param name="production">Only an existing production Navy may incur a proclamation obligation.</param>
    /// <param name="ct">Cancels the conversion before commit.</param>
    public async Task ConvertEstablishmentsAsync(bool production, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

            ulong[] pending = await db.CrabSettings
                .Where(settings => settings.ActVersion != 2)
                .Select(settings => settings.GuildId)
                .ToArrayAsync(ct);

            foreach (ulong guild in pending)
                await ConvertGuildAsync(guild, production, ct);
        }
        finally
        {
            _writer.Release();
        }
    }

    private static Crab[] Establish(BotDbContext db, CrabSettings settings, Crab[] roster, TermSnapshot[] terms, bool production)
    {
        if (settings.CommissionedAtUtc.HasValue)
        {
            ValidateHistory(settings, roster, terms);
            roster = Activate(db, settings.GuildId, roster, terms);

            if (production && settings.GuildId == Proclamation.Guild)
                settings.Proclamation = Proclamation.Pending.Write();
        }
        else if (roster.Length != 0 || terms.Length != 0)
            throw new InvalidDataException("An uncommissioned guild has service records.");

        return roster;
    }

    private static void ValidateHistory(CrabSettings settings, Crab[] roster, TermSnapshot[] terms)
    {
        if (terms.Length == 0 || terms[0].Start != settings.CommissionedAtUtc || terms[^1].End.HasValue)
            throw new InvalidDataException("The original appointment or open term is missing.");

        for (int i = 0; i < terms.Length; i++)
        {
            TermSnapshot term = terms[i];

            if (term.Sequence != i + 1 || term.End < term.Start || (i > 0 && terms[i - 1].End != term.Start))
                throw new InvalidDataException("Discontinuous command history.");
        }

        // In the old Navy only accession or the incumbent sailing raised the maximum.
        long grand = roster
            .Sum(officer => checked(officer.GrandFleetCommands + officer.GrandArmadaCommands));

        long maximum = roster
            .Max(officer => officer.Expeditions);

        if (maximum != checked(terms.LongLength - 1 + grand))
            throw new InvalidDataException("The original service and command totals disagree.");
    }

    private static Crab[] Activate(BotDbContext db, ulong guild, Crab[] roster, TermSnapshot[] terms)
    {
        int incumbent = terms[^1].Holder;

        IEnumerable<int> holders = terms
            .Select(term => term.Holder)
            .Distinct();

        Navy navy = Navy.ConvertRoster(guild, roster, incumbent, holders);

        foreach (Crab original in roster)
        {
            Crab converted = navy.Find(original.ServiceNumber);
            Crab expected = original with { Active = converted.Active, CareerHigh = Math.Max(original.CareerHigh, converted.CareerHigh) };

            if (converted != expected || converted.Adjustment != 0)
                throw new InvalidDataException("Conversion altered an officer's identity or service.");

            if (original != converted)
                db.Attach(converted)
                    .OriginalValues.SetValues(original);
        }

        return navy.Personnel.ToArray();
    }

    private static Task<Crab[]> PersonnelAsync(BotDbContext db, ulong guild, CancellationToken ct) =>
        db.Crabs
            .AsNoTracking()
            .Where(officer => officer.GuildId == guild)
            .OrderBy(officer => officer.ServiceNumber)
            .ToArrayAsync(ct);

    private static Task<TermSnapshot[]> TermsAsync(BotDbContext db, ulong guild, CancellationToken ct) =>
        db.CrabTenures
            .Where(term => term.GuildId == guild)
            .OrderBy(term => term.Sequence)
            .Select(term => new TermSnapshot(
                term.Sequence,
                term.Holder,
                term.StartedAtUtc,
                term.EndedAtUtc,
                term.InteractionId,
                term.IncomingRevision,
                term.OutgoingRevision))
            .ToArrayAsync(ct);

    private static async Task<PlayerSnapshot[]> RegisterAsync(BotDbContext db, ulong guild, CancellationToken ct)
    {
        // All Distinctions are null on the first pass, reducing Order to the pre-Act ordering.
        ulong[] order = await CrabBoards.Order(CrabRecords.Standings(db, guild))
            .Select(row => row.UserId)
            .ToArrayAsync(ct);

        Dictionary<ulong, CrabPlayer> players = await db.CrabPlayers
            .AsNoTracking()
            .Where(player => player.GuildId == guild)
            .ToDictionaryAsync(player => player.UserId, ct);

        return order
            .Select(id => players[id])
            .Select(player => new PlayerSnapshot(
                player.UserId,
                player.LastInvokedAt,
                player.LastInteractionId,
                player.PersonalBest,
                player.BestCp,
                player.BestPositionSum,
                player.BestAchievedAtUtc))
            .ToArray();
    }

    private async Task ConvertGuildAsync(ulong guild, bool production, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);

        CrabSettings settings = await db.CrabSettings
            .SingleAsync(row => row.GuildId == guild, ct);

        if (settings.ActVersion != 0 || settings.Proclamation is not null)
            throw new InvalidDataException("Unexpected Crabs establishment version or proclamation.");

        PlayerSnapshot[] before = await RegisterAsync(db, guild, ct);
        Crab[] roster = await PersonnelAsync(db, guild, ct);
        TermSnapshot[] terms = await TermsAsync(db, guild, ct);

        roster = Establish(db, settings, roster, terms, production);

        CrabPlayer[] players = await db.CrabPlayers
            .Where(player => player.GuildId == guild)
            .ToArrayAsync(ct);

        foreach (CrabPlayer player in players)
            HistoricalScore.Convert(player, settings.CommissionedAtUtc.HasValue, ct);

        settings.ActVersion = 2;
        await db.SaveChangesAsync(ct);

        // Read through the provider before COMMIT. This checks every place (including 51+) with the
        // exact public comparator, as well as the preserved fields, against fresh database values.
        PlayerSnapshot[] after = await RegisterAsync(db, guild, ct);
        Crab[] saved = await PersonnelAsync(db, guild, ct);
        TermSnapshot[] history = await TermsAsync(db, guild, ct);

        if (!before.SequenceEqual(after) || !roster.SequenceEqual(saved) || !terms.SequenceEqual(history))
            throw new InvalidDataException("The Crabs conversion changed historical records.");

        await CommitEstablishmentAsync(transaction, guild, ct);
    }

    private async Task CommitEstablishmentAsync(IDbContextTransaction transaction, ulong guild, CancellationToken ct)
    {
        try
        {
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (MayHaveCommitted(error))
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(VerificationTimeout);
            await using BotDbContext check = await contexts.CreateDbContextAsync(timeout.Token);
            CrabSettings? saved = await check.CrabSettings.FindAsync([guild], timeout.Token);

            if (saved?.ActVersion != 2)
                throw;
        }
    }

    private sealed record TermSnapshot(
        long Sequence,
        int Holder,
        DateTimeOffset Start,
        DateTimeOffset? End,
        ulong? Interaction,
        long? Incoming,
        long? Outgoing);

    private sealed record PlayerSnapshot(
        ulong User,
        DateTimeOffset LastCall,
        ulong? Interaction,
        int Count,
        int Cp,
        int? Sum,
        DateTimeOffset? Achieved);
}