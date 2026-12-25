using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Serialises game writes and publication checkpoints on a single shared semaphore.</summary>
/// <param name="contexts">Creates a fresh context for each operation and independent commit check.</param>
/// <param name="clock">Dates calls, name changes, and Gazette reservations.</param>
/// <param name="draws">Source of crew and precedence draws, defaulting to the shared generator.</param>
public sealed partial class CrabGame(IDbContextFactory<BotDbContext> contexts, TimeProvider clock, Random? draws = null)
{
    private static readonly TimeSpan VerificationTimeout = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim _writer = new SemaphoreSlim(initialCount: 1, maxCount: 1);
    private readonly Random _draws = draws ?? Random.Shared;

    /// <summary>Saves distinct destinations and commissions the Navy on first use. Board delivery follows in the worker.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="gameplayChannelId">Text channel for calls.</param>
    /// <param name="boardChannelId">Text channel for the ordered boards and Gazette.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>Configured after the save, or SameChannel without changing either destination.</returns>
    public async Task<CrabSetup> ConfigureAsync(ulong guildId, ulong gameplayChannelId, ulong boardChannelId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfZero(guildId);
        ArgumentOutOfRangeException.ThrowIfZero(gameplayChannelId);
        ArgumentOutOfRangeException.ThrowIfZero(boardChannelId);

        if (gameplayChannelId == boardChannelId)
            return CrabSetup.SameChannel;

        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabSettings? settings = await db.CrabSettings.FindAsync([guildId], ct);

            if (settings is null)
            {
                settings = new CrabSettings { GuildId = guildId };
                db.CrabSettings.Add(settings);
            }

            if (settings.CommissionedAtUtc is null)
            {
                (Navy navy, _) = await CommissionAsync(db, settings, NowUtc(), ct);
                db.Crabs.AddRange(navy.Personnel.ToArray());
            }

            settings.GameplayChannelId = gameplayChannelId;
            settings.BoardChannelId = boardChannelId;
            await db.SaveChangesAsync(ct);
            Refresh(guildId, RefreshScope.Configuration);
            return CrabSetup.Configured;
        }
        finally
        {
            _writer.Release();
        }
    }

    // Cancellation before SaveChanges is checked separately. Once the write starts, a lost
    // connection or cancelled read of COMMIT can leave us without an acknowledgement.
    private static bool MayHaveCommitted(Exception error)
    {
        bool interrupted = false;

        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            // A server rejection is definitive even if a provider wraps it as a timeout or cancellation.
            if (cause is PostgresException or DbUpdateConcurrencyException)
                return false;

            if (cause is TimeoutException
                or IOException
                or SocketException
                or OperationCanceledException
                or NpgsqlException { IsTransient: true, InnerException: null })
                interrupted = true;
        }

        return interrupted;
    }

    // PostgreSQL timestamps have microsecond precision. Use the same instant for dispatch, history, and recovery.
    private DateTimeOffset NowUtc()
    {
        DateTimeOffset now = clock.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}