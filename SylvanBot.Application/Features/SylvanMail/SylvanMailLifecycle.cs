using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SylvanBot.Application.Infrastructure.Data;
using static SylvanBot.Application.Features.SylvanMail.SylvanMailConversations;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailLifecycle(
    IDbContextFactory<BotDbContext> contexts,
    ISylvanMailForum forum,
    SylvanMailLocks locks,
    ILogger<SylvanMailLifecycle> logger)
{
    public async Task<bool> MarkReadAsync(ulong guildId, ulong forumId, ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        SylvanMailConversation? post = await CurrentPosts(db)
            .SingleOrDefaultAsync(item => item.GuildId == guildId && item.ForumId == forumId && item.ThreadId == threadId, ct);

        if (post is null)
            return false;

        if (post.MarkRead())
        {
            await db.SaveChangesAsync(ct);
            await SyncAsync(db, post, ct);
        }

        return true;
    }

    public async Task<PostUpdateOutcome> ResolveAsync(ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        var mapped = from post in db.SylvanMailConversations
            join settings in db.SylvanMailSettings on new { post.GuildId, post.ForumId } equals new { settings.GuildId, settings.ForumId }
            where post.ThreadId == threadId && !post.Retired
            select new { Post = post, settings.CloseAfterHours };

        var current = await mapped
                .SingleOrDefaultAsync(ct)
            ?? throw NotMapped();

        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (current.Post.ClosesAt is { } existing && existing <= now)
            return new PostUpdateOutcome.AlreadyDue(existing);

        current.Post.Resolve(now.AddHours(current.CloseAfterHours));
        return await SaveResolutionAsync(db, current.Post, ct);
    }

    public async Task<PostUpdateOutcome> UnresolveAsync(ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        SylvanMailConversation post = await CurrentPosts(db)
                .SingleOrDefaultAsync(item => item.ThreadId == threadId, ct)
            ?? throw NotMapped();

        post.Unresolve();
        return await SaveResolutionAsync(db, post, ct);
    }

    public async Task CloseDueAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IOrderedQueryable<SylvanMailConversation> due = ManagedPosts(db)
            .Where(post => !post.Closed && post.ClosesAt <= now)
            .OrderBy(post => post.ClosesAt);

        await ForEachEligiblePostAsync(db, due, SyncAsync, ct);
    }

    public async Task MaintainAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IQueryable<SylvanMailConversation> pending = ManagedPosts(db)
            .Where(post => post.Closed || post.ClosesAt == null || post.ClosesAt > now)
            .Where(post => post.StatusPending || (!post.Closed && (post.NextRefreshAt == null || post.NextRefreshAt <= now)));

        await ForEachEligiblePostAsync(db, pending, SyncAsync, ct);
    }

    public async Task RestoreOpenPostsAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IQueryable<SylvanMailConversation> open = ManagedPosts(db)
            .Where(post => !post.Closed)
            .Where(post => post.ClosesAt == null || post.ClosesAt > now);

        await ForEachEligiblePostAsync(db, open, RestorePostAsync, ct);
    }

    internal async Task<PostUpdateOutcome> SyncAsync(BotDbContext db, SylvanMailConversation post, CancellationToken ct)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool close = post.ClosesAt <= now;
        bool refresh = !close && (post.NextRefreshAt is null || post.NextRefreshAt <= now);
        PostUpdateOutcome outcome = await forum.SyncPostAsync(post, close, refresh, ct);

        if (outcome is PostUpdateOutcome.Missing)
            return outcome;

        post.Closed = close;
        post.StatusPending = outcome is PostUpdateOutcome.TagPending;

        if (refresh)
            post.NextRefreshAt = now.AddDays(1);

        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync(ct);

        return outcome;
    }

    internal async Task<PostUpdateOutcome> SaveResolutionAsync(BotDbContext db, SylvanMailConversation post, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);

        try
        {
            return await SyncAsync(db, post, ct);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("ModMail could not update post {ThreadId}: {Error}", post.ThreadId, exception.GetType().Name);
            return new PostUpdateOutcome.Unconfirmed { Deadline = post.ClosesAt.ToOptional() };
        }
    }

    private static IQueryable<SylvanMailConversation> ManagedPosts(BotDbContext db) =>
        CurrentPosts(db)
            .Where(post => post.Status != null && post.Status != SylvanMailStatus.LegacyUnresolved);

    private static BotCommandException NotMapped() => new BotCommandException("Use this command in a mapped post in the current ModMail forum.");

    private async Task<PostUpdateOutcome> RestorePostAsync(BotDbContext db, SylvanMailConversation post, CancellationToken ct)
    {
        post.StatusPending = true;
        await db.SaveChangesAsync(ct);
        return await SyncAsync(db, post, ct);
    }

    private async Task ForEachEligiblePostAsync(
        BotDbContext db,
        IQueryable<SylvanMailConversation> candidates,
        Func<BotDbContext, SylvanMailConversation, CancellationToken, Task<PostUpdateOutcome>> update,
        CancellationToken ct)
    {
        Guid[] ids = await candidates
            .Select(post => post.Id)
            .ToArrayAsync(ct);

        foreach (Guid id in ids)
        {
            using IDisposable mailbox = await locks.MailboxAsync(ct);

            try
            {
                // A new DM or /modmail unresolve may have cancelled closure while we waited.
                SylvanMailConversation? post = await candidates.SingleOrDefaultAsync(item => item.Id == id, ct);

                if (post is null)
                    continue;

                if (await update(db, post, ct) is PostUpdateOutcome.Missing)
                {
                    post.Retired = true;
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("ModMail maintenance failed for conversation {ConversationId}: {Error}", id, exception.GetType().Name);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}