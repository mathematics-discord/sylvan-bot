using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    private readonly ConcurrentDictionary<ulong, RefreshScope> _dirty = new ConcurrentDictionary<ulong, RefreshScope>();

    /// <summary>Extent of the next board refresh. Broader requests take precedence when events coalesce.</summary>
    public enum RefreshScope
    {
        /// <summary>Call credit may change the four live boards but cannot change a closed day.</summary>
        Scores,

        /// <summary>Verify every post, including the current Gazette and its supplement.</summary>
        All,

        /// <summary>Recheck destinations immediately, clearing any retry delay.</summary>
        Configuration,
    }

    /// <summary>Requests background maintenance without performing Discord I/O.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="scope">The broadest work this change requires.</param>
    public void Refresh(ulong guildId, RefreshScope scope = RefreshScope.All) =>
        _dirty.AddOrUpdate(guildId, scope, (_, pending) => pending > scope ? pending : scope);

    /// <summary>Drains coalesced requests for the single publication worker.</summary>
    /// <returns>Guilds awaiting work and the broadest scope requested for each.</returns>
    public IReadOnlyDictionary<ulong, RefreshScope> TakeChanges()
    {
        Dictionary<ulong, RefreshScope> changes = [];

        foreach (var guildId in _dirty.Keys)
            if (_dirty.TryRemove(guildId, out RefreshScope scope))
                changes.Add(guildId, scope);

        return changes;
    }

    /// <summary>
    /// Rechecks the observed state and saves a publication transition. Confirming new coverage also prunes its inputs
    /// atomically.
    /// </summary>
    /// <param name="observed">Settings used for the Discord operation, advanced after a confirmed save.</param>
    /// <param name="update">Proposed state, observed receipt, or definitive rejection.</param>
    /// <param name="ct">Cancels normal work. An interrupted save gets a separate verification deadline.</param>
    /// <param name="legacyRemoved">True after verified removal or absence of the original leaderboard.</param>
    /// <returns>The durable checkpoint. A move during a send can preserve cleanup evidence and still interrupt the run.</returns>
    public async Task<CrabPublication> CheckpointAsync(
        CrabSettings observed,
        CrabPublication.Update update,
        CancellationToken ct,
        bool legacyRemoved = false)
    {
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabSettings? settings = await db.CrabSettings.FindAsync([observed.GuildId], ct);

            if (settings is null || !SameCheckpoint(settings, observed))
                throw new InvalidOperationException("The crab destination or coverage changed during publication.");

            CrabPublication previous = CrabPublication.Read(settings.Publication);
            var moved = settings.BoardChannelId != observed.BoardChannelId;

            CrabPublication next = update switch
            {
                CrabPublication.Receipt sent when sent.Id != settings.MessageId =>
                    previous.Confirm(settings.BoardChannelId ?? 0, sent.Id, sent.Attachment, sent.Complete),
                CrabPublication.Rejection => previous.Reject(),
                CrabPublication state when !moved => state,
                _ => throw new InvalidOperationException("Publication destination changed."),
            };

            Validate(previous, observed, next, NowUtc());
            await CheckCirculationAsync(db, settings, previous, next, ct);
            settings.Publication = next.Write();

            if (legacyRemoved)
                settings.MessageId = 0;

            await SaveCheckpointAsync(db, settings, previous, next, ct);
            observed.Publication = settings.Publication;
            observed.MessageId = settings.MessageId;

            // A verified send in a displaced channel is now durable cleanup evidence.
            if (moved)
                throw new InvalidOperationException("Publication destination changed.");

            return next;
        }
        finally
        {
            _writer.Release();
        }
    }

    private static bool SameCheckpoint(CrabSettings current, CrabSettings observed) =>
        current.MessageId == observed.MessageId
        && current.ChannelId == observed.ChannelId
        && current.ClosedThrough == observed.ClosedThrough;

    // Establish a precise cutoff for button choices under the writer. Later choices belong to the next issue.
    private static async Task CheckCirculationAsync(
        BotDbContext db,
        CrabSettings settings,
        CrabPublication previous,
        CrabPublication next,
        CancellationToken ct)
    {
        if (previous.Sending is not null || next.Sending?.NotifyRole is not { } role)
            return;

        if (settings.GazetteRoleId != role || next.Sending.Issue is not { } issue || !previous.FirstPublication(issue))
            throw new InvalidOperationException("Only an unissued Gazette can notify the current role.");

        var pending = await db.GazetteSubscribers
            .Where(row => row.GuildId == settings.GuildId && !row.Absent)
            .AnyAsync(row => !row.Subscribed || row.AppliedRoleId != role, ct);

        if (pending)
            throw new InvalidOperationException("Subscriber changes are still pending.");
    }

    private static void Validate(CrabPublication previous, CrabSettings observed, CrabPublication next, DateTimeOffset now)
    {
        if (!SamePublication(observed.Publication, previous))
            throw new InvalidOperationException("The publication checkpoint changed.");

        if (next.Sending is { } sending && sending != previous.Sending)
        {
            Optional<GazetteIssue> due = previous.Next(observed, now);

            if (!sending.CanReserve(observed.BoardChannelId, previous.Current, due))
                throw new InvalidOperationException("The destination or due issue changed before reservation.");
        }

        if (next.Current != previous.Current && (previous.Sending?.Issue != next.Current || previous.Sending?.Channel != observed.BoardChannelId))
            throw new InvalidOperationException("The issue does not match the outstanding delivery.");
    }

    // PostgreSQL jsonb normalises whitespace and property order.
    private static bool SamePublication(string? json, CrabPublication expected) =>
        string.Equals(CrabPublication.Read(json).Write(), expected.Write(), StringComparison.Ordinal);

    private static async Task PublishAsync(BotDbContext db, ulong guildId, GazetteIssue issue, CancellationToken ct)
    {
        DateTimeOffset from = GazetteIssue.Midnight(issue.From);
        DateTimeOffset end = GazetteIssue.Midnight(issue.Through.AddDays(1));
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);

        await db.CrabPromotions
            .Where(row => row.GuildId == guildId && row.OccurredAtUtc >= from && row.OccurredAtUtc < end)
            .ExecuteDeleteAsync(ct);

        await db.CrabEditions
            .Where(row => row.GuildId == guildId && row.Day < issue.From)
            .ExecuteDeleteAsync(ct);

        await transaction.CommitAsync(ct);
    }

    private async Task SaveCheckpointAsync(
        BotDbContext db,
        CrabSettings settings,
        CrabPublication previous,
        CrabPublication next,
        CancellationToken ct)
    {
        try
        {
            if (next.Current is { } issue && issue != previous.Current)
                await PublishAsync(db, settings.GuildId, issue, ct);
            else
                await db.SaveChangesAsync(ct);
        }
        catch (Exception error) when (MayHaveCommitted(error))
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(VerificationTimeout);
            await using BotDbContext check = await contexts.CreateDbContextAsync(timeout.Token);
            CrabSettings? saved = await check.CrabSettings.FindAsync([settings.GuildId], timeout.Token);

            if (saved is null || saved.MessageId != settings.MessageId || !SamePublication(saved.Publication, next))
                throw;
        }
    }
}
