using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    private static void ValidateHistory(CrabTenure[] history, DateTimeOffset commissioned)
    {
        if (history.Length == 0 || history[^1].EndedAtUtc.HasValue)
            throw new InvalidOperationException("A commissioned Navy must have an open tenure.");

        DateTimeOffset? start = commissioned;
        for (var i = 0; i < history.Length; i++)
        {
            CrabTenure term = history[i];
            var invalidPeriod = term.StartedAtUtc != start || term.EndedAtUtc < term.StartedAtUtc;
            var invalidAccession = term.InteractionId.HasValue != (i > 0) || (i > 0 && history[i - 1].Holder == term.Holder);
            if (term.Sequence != i + 1 || invalidPeriod || invalidAccession)
                throw new InvalidOperationException("Inconsistent succession history.");

            start = term.EndedAtUtc;
        }
    }

    private static CrabSummon.Accession Succeed(BotDbContext db, CrabTenure[] history, int incoming, ulong interactionId, DateTimeOffset now)
    {
        CrabTenure outgoing = history[^1];
        if (now < outgoing.StartedAtUtc)
            throw new InvalidOperationException("A tenure cannot end before it starts.");

        outgoing.EndedAtUtc = now;
        CrabTenure next = new CrabTenure
        {
            GuildId = outgoing.GuildId,
            Sequence = outgoing.Sequence + 1,
            Holder = incoming,
            StartedAtUtc = now,
            InteractionId = interactionId,
        };
        db.CrabTenures.Add(next);

        var previousTerms = history
            .LongCount(term => term.Holder == incoming);

        return new CrabSummon.Accession(next.Sequence, previousTerms + 1, outgoing.Holder, now - outgoing.StartedAtUtc);
    }

    // Both reads run under the one writer permit, so the roster and tenure list describe the same call.
    private async Task<(Navy Navy, CrabTenure[] History)> LoadNavyAsync(
        BotDbContext db, CrabSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        var guildId = settings.GuildId;
        CrabTenure[] history = await db.CrabTenures
            .Where(term => term.GuildId == guildId)
            .OrderBy(term => term.Sequence)
            .ToArrayAsync(ct);
        Crab[] personnel = await db.Crabs
            .AsNoTracking()
            .Where(crab => crab.GuildId == guildId)
            .ToArrayAsync(ct);

        if (settings.CommissionedAtUtc is DateTimeOffset commissioned)
        {
            ValidateHistory(history, commissioned);
            return (Navy.Reconstruct(guildId, personnel, history[^1].Holder), history);
        }

        if (history.Length != 0 || personnel.Length != 0)
            throw new InvalidOperationException("An uncommissioned guild already has Navy records.");

        Navy navy = Navy.Commission(guildId, _draws.Next);
        settings.CommissionedAtUtc = now;
        CrabTenure inaugural = new CrabTenure { GuildId = guildId, Sequence = 1, Holder = navy.Incumbent, StartedAtUtc = now };
        db.CrabTenures.Add(inaugural);
        return (navy, [inaugural]);
    }
}
