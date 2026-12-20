using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    private readonly ConcurrentDictionary<ulong, bool> _dirty = new ConcurrentDictionary<ulong, bool>();

    public void Refresh(ulong guildId, bool configured = false)
    {
        if (configured)
            _dirty[guildId] = true;
        else
            _dirty.TryAdd(guildId, false);
    }

    public IDictionary<ulong, bool> TakeChanges()
    {
        Dictionary<ulong, bool> changes = [];
        foreach (var guildId in _dirty.Keys)
            if (_dirty.TryRemove(guildId, out var configured))
                changes.Add(guildId, configured);

        return changes;
    }

    public async Task<CrabPublication> CheckpointAsync(CrabSettings observed, CrabPublication.Update update, CancellationToken ct, bool legacyRemoved = false)
    {
        await _calls.WaitAsync(ct);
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
                CrabPublication.Receipt sent => previous.Confirm(settings.BoardChannelId ?? 0, sent.Id, sent.Attachment, sent.Complete),
                CrabPublication.Rejection => previous.Reject(),
                CrabPublication state when !moved => state,
                _ => throw new InvalidOperationException("Publication destination changed."),
            };
            Validate(previous, observed, next, NowUtc());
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
            _calls.Release();
        }
    }

    private static bool SameCheckpoint(CrabSettings current, CrabSettings observed) =>
        current.MessageId == observed.MessageId
        && current.ChannelId == observed.ChannelId && current.ClosedThrough == observed.ClosedThrough;

    private static void Validate(CrabPublication previous, CrabSettings observed, CrabPublication next, DateTimeOffset now)
    {
        if (!SamePublication(observed.Publication, previous))
            throw new InvalidOperationException("The publication checkpoint changed.");

        if (next.Sending is { } sending && sending != previous.Sending)
        {
            var due = previous.Next(observed, now);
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
        BotDbContext db, CrabSettings settings, CrabPublication previous, CrabPublication next, CancellationToken ct)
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
            await using BotDbContext check = await contexts.CreateDbContextAsync(ct);
            CrabSettings? saved = await check.CrabSettings.FindAsync([settings.GuildId], ct);
            if (saved is null || saved.MessageId != settings.MessageId || !SamePublication(saved.Publication, next))
                throw;
        }
    }
}
