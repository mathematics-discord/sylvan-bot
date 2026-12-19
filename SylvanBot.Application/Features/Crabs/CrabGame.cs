using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed class CrabGame(IDbContextFactory<BotDbContext> contexts, TimeProvider clock)
{
    public const int FirstMessageLimit = 67;
    public const int Odds = 420;
    public const int Places = 20;

    // Each crab independently summons the next. Surviving 67 times has probability 1/420.
    private static readonly double ContinueProbability = Math.Pow(Odds, -1.0 / FirstMessageLimit);
    private readonly SemaphoreSlim _calls = new SemaphoreSlim(1, 1);

    public async Task<CrabCall> CallAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        await _calls.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabPlayer? player = await db.CrabPlayers.FindAsync([guildId, userId], ct);

            if (player is null)
            {
                player = new CrabPlayer { GuildId = guildId, UserId = userId };
                db.CrabPlayers.Add(player);
            }

            var count = 1;

            while (Random.Shared.NextDouble() < ContinueProbability)
                count++;

            CrabCall call = player.Record(count, clock.GetUtcNow());

            if (call is int)
                await db.SaveChangesAsync(ct);

            return call;
        }
        finally
        {
            _calls.Release();
        }
    }

    public async Task<Standing[]> LeaderboardAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        // Randomise before the cutoff. One extra row reveals a tie for last place.
        return await db.CrabPlayers
            .Where(player => player.GuildId == guildId)
            .Select(player => new { player.UserId, player.PersonalBest, Roll = EF.Functions.Random() })
            .OrderByDescending(row => row.PersonalBest)
            .ThenByDescending(row => row.Roll)
            .Take(Places + 1)
            .Select(row => new Standing(row.UserId, row.PersonalBest, row.Roll))
            .ToArrayAsync(ct);
    }

    public sealed record Standing(ulong UserId, int Best, double Roll);
}