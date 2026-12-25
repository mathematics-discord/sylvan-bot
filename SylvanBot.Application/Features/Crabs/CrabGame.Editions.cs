using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    /// <summary>Reserves an issue and its exact reporting interval under the same writer as Navy credit.</summary>
    /// <param name="observed">Current leaderboard destination and publication checkpoint.</param>
    /// <param name="ct">Cancels preparation before delivery.</param>
    /// <returns>The committed checkpoint. An existing reservation always takes precedence over a later deadline.</returns>
    public async Task<CrabPublication> PrepareIssueAsync(CrabSettings observed, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

            CrabSettings settings = await db.CrabSettings
                .SingleAsync(row => row.GuildId == observed.GuildId, ct);

            CrabPublication state = CrabPublication.Read(settings.Publication);

            if (settings.BoardChannelId != observed.BoardChannelId || !SamePublication(observed.Publication, state))
                throw new InvalidOperationException("The publication checkpoint changed before press time.");

            if (state.Prepared is not null || !state.Next(settings, NowUtc()).TryGet(out GazetteIssue? issue))
                return state;

            (Navy navy, _) = await LoadNavyAsync(db, settings.GuildId, ct);
            GazetteClose closing = ClosingFacts(settings, navy, issue);
            GazettePaper paper = await ProceedingsAsync(db, settings, state.Printed, issue, navy, closing, ct);

            CrabPublication next = state with { Prepared = paper };
            settings.GazetteClose = closing.Write();
            settings.Publication = next.Write();
            await SaveCheckpointAsync(db, settings, state, next, ct);
            observed.Publication = settings.Publication;
            observed.GazetteClose = settings.GazetteClose;
            return next;
        }
        finally
        {
            _writer.Release();
        }
    }

    private static GazetteClose ClosingFacts(CrabSettings settings, Navy navy, GazetteIssue issue)
    {
        DateTimeOffset end = issue.EndUtc!.Value;

        if (issue.Number == 1)
        {
            if (settings.GazetteClose is not null)
                throw new InvalidDataException("The original Gazette checkpoint is missing.");

            return GazetteClose.Capture(end, navy, settings.Watches);
        }

        GazetteClose saved = GazetteClose.Read(settings.GazetteClose ?? throw new InvalidDataException("Missing closing snapshot."));

        if (saved.EndUtc > end)
            throw new InvalidDataException("The requested watch has already passed.");

        // No mutation has crossed this deadline if the previous close is still on file.
        return saved.EndUtc == end ? saved : GazetteClose.Capture(end, navy, settings.Watches);
    }

    private static async Task<GazettePaper> ProceedingsAsync(
        BotDbContext db,
        CrabSettings settings,
        GazettePaper? previous,
        GazetteIssue issue,
        Navy navy,
        GazetteClose closing,
        CancellationToken ct)
    {
        DateTimeOffset start = issue.StartUtc!.Value;
        DateTimeOffset end = closing.EndUtc;
        ulong guild = settings.GuildId;
        bool first = issue.Number == 1;

        if (!first && previous?.Issue.EndUtc != start)
            throw new InvalidDataException("The preceding Gazette is missing.");

        (int opening, GazetteDay.Change[] changes) = await SuccessionsAsync(db, guild, start, end, first, ct);
        GazetteDay[] legacy = first ? await LegacyDaysAsync(db, settings, end, ct) : [];

        CrabPromotion[] promotions = await db.CrabPromotions
            .AsNoTracking()
            .Where(row => row.GuildId == guild && row.OccurredAtUtc >= start && row.OccurredAtUtc < end)
            .ToArrayAsync(ct);

        Dictionary<int, Crab> officers = navy.Personnel
            .ToArray()
            .ToDictionary(crab => crab.ServiceNumber);

        GazetteDay proceedings = GazetteDay.Close(start, end, changes, promotions, officers, closing.Watch, legacy);
        GazetteClose.Figures period = closing.Totals.Since(previous?.Totals);
        return new GazettePaper(issue, proceedings, first ? opening : null, closing.WatchGrade, closing.Totals, period, []);
    }

    private static async Task<GazetteDay[]> LegacyDaysAsync(BotDbContext db, CrabSettings settings, DateTimeOffset end, CancellationToken ct)
    {
        // Whole commissioning days can supply promotion maxima. A gap might be the result of an earlier publication.
        CrabEdition[] rows = await db.CrabEditions
            .AsNoTracking()
            .Where(row => row.GuildId == settings.GuildId)
            .OrderBy(row => row.Day)
            .ToArrayAsync(ct);

        DateOnly first = GazetteIssue.Day(settings.CommissionedAtUtc!.Value);
        int expected = settings.ClosedThrough is { } through ? through.DayNumber - first.DayNumber + 1 : 0;

        if (rows.Length != expected)
            throw new InvalidDataException("Legacy Gazette coverage is missing or pruned. Check earlier publication before founding Nº 0001.");

        GazetteDay[] days = new GazetteDay[rows.Length];

        for (int i = 0; i < days.Length; i++)
        {
            GazetteDay day = GazetteDay.Read(rows[i].Proceedings);

            if (day.Date != first.AddDays(i) || rows[i].Day != day.Date || GazetteIssue.Midnight(day.Date.AddDays(1)) > end)
                throw new InvalidDataException("Legacy proceedings do not cover complete, consecutive reporting days.");

            days[i] = day;
        }

        return days;
    }

    private static async Task<(int Opening, GazetteDay.Change[] Changes)> SuccessionsAsync(
        BotDbContext db,
        ulong guildId,
        DateTimeOffset start,
        DateTimeOffset end,
        bool first,
        CancellationToken ct)
    {
        // Include the outgoing term even if relief coincided exactly with the lower bound.
        var terms = await db.CrabTenures
            .AsNoTracking()
            .Where(term => term.GuildId == guildId)
            .Where(term => term.StartedAtUtc < end)
            .Where(term => term.EndedAtUtc == null || term.EndedAtUtc >= start)
            .OrderBy(term => term.Sequence)
            .Select(term => new
            {
                Term = term,
                Restoration = db.CrabTenures
                    .Where(earlier => earlier.GuildId == guildId)
                    .Where(earlier => earlier.Holder == term.Holder)
                    .Any(earlier => earlier.Sequence < term.Sequence),
            })
            .ToArrayAsync(ct);

        if (terms.Length == 0 || terms[^1].Term.EndedAtUtc < end)
            throw new InvalidDataException("Missing command history at the close of the Gazette.");

        CrabTenure opening = terms[0].Term;
        bool missingOpening = first ? opening.Sequence != 1 || opening.StartedAtUtc != start : opening.StartedAtUtc >= start;

        if (missingOpening)
            throw new InvalidDataException("Missing opening command history for the Gazette.");

        GazetteDay.Change[] changes = new GazetteDay.Change[terms.Length - 1];

        for (int i = 1; i < terms.Length; i++)
        {
            CrabTenure previous = terms[i - 1].Term;
            CrabTenure next = terms[i].Term;

            if (next.Sequence != previous.Sequence + 1 || previous.EndedAtUtc != next.StartedAtUtc)
                throw new InvalidDataException("Discontinuous command history for the Gazette.");

            changes[i - 1] = new GazetteDay.Change(
                next.Sequence,
                next.StartedAtUtc,
                new GazetteDay.Officer(next.Holder, next.IncomingRevision),
                new GazetteDay.Officer(previous.Holder, next.OutgoingRevision),
                terms[i].Restoration,
                previous.StartedAtUtc);
        }

        return (opening.Holder, changes);
    }
}