using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    private static async Task<CrabSummon.Accession> SucceedAsync(
        BotDbContext db,
        CrabTenure outgoing,
        Navy navy,
        ulong interactionId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (now < outgoing.StartedAtUtc)
            throw new InvalidOperationException("A tenure cannot end before it starts.");

        int incoming = navy.Incumbent;

        long previousTerms = await db.CrabTenures
            .LongCountAsync(term => term.GuildId == outgoing.GuildId && term.Holder == incoming, ct);

        // The inaugural term can still be awaiting insertion when the first Ship deposes its holder.
        outgoing.EndedAtUtc = now;

        CrabTenure next = new CrabTenure
        {
            GuildId = outgoing.GuildId,
            Sequence = outgoing.Sequence + 1,
            Holder = incoming,
            StartedAtUtc = now,
            InteractionId = interactionId,
            IncomingRevision = navy.AtPosition(1).Crab.NameRevision,
            OutgoingRevision = navy.ByServiceNumber(outgoing.Holder).Crab.NameRevision,
        };

        db.CrabTenures.Add(next);
        return new CrabSummon.Accession(previousTerms + 1, now - outgoing.StartedAtUtc);
    }

    private static async Task<(Navy Navy, CrabTenure Term)> LoadNavyAsync(BotDbContext db, ulong guildId, CancellationToken ct)
    {
        CrabTenure open = await db.CrabTenures
            .SingleAsync(term => term.GuildId == guildId && term.EndedAtUtc == null, ct);

        Crab[] personnel = await db.Crabs
            .AsNoTracking()
            .Where(crab => crab.GuildId == guildId)
            .ToArrayAsync(ct);

        return (Navy.Reconstruct(guildId, personnel, open.Holder), open);
    }

    private async Task<(Navy Navy, CrabTenure Term)> CommissionAsync(
        BotDbContext db,
        CrabSettings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ulong guildId = settings.GuildId;

        bool hasHistory = await db.CrabTenures
            .AnyAsync(term => term.GuildId == guildId, ct);

        bool hasPersonnel = await db.Crabs
            .AnyAsync(crab => crab.GuildId == guildId, ct);

        if (hasHistory || hasPersonnel)
            throw new InvalidOperationException("An uncommissioned guild already has Navy records.");

        Navy navy = Navy.Commission(guildId, _draws.Next);
        settings.ActVersion = 2;
        settings.CommissionedAtUtc = now;
        CrabTenure inaugural = new CrabTenure { GuildId = guildId, Sequence = 1, Holder = navy.Incumbent, StartedAtUtc = now };
        db.CrabTenures.Add(inaugural);
        return (navy, inaugural);
    }
}