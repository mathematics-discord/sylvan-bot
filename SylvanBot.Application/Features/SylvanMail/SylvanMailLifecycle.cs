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
    public async Task<Optional<ulong>> ConversationUserAsync(ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        var userId = await CurrentPosts(db)
            .Where(post => post.ThreadId == threadId)
            .Select(post => (ulong?)post.UserId)
            .SingleOrDefaultAsync(ct);

        return userId.HasValue ? new Optional<ulong>(userId.Value) : default;
    }

    public async Task MarkReadAsync(ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        SylvanMailConversation? post = await CurrentPosts(db)
            .SingleOrDefaultAsync(item => item.ThreadId == threadId, ct);

        if (post?.MarkRead() != true)
            return;

        await db.SaveChangesAsync(ct);
        await SyncAsync(db, post, ct);
    }

    public async Task<(DateTimeOffset Deadline, PostUpdateOutcome Outcome)> ResolveAsync(ulong threadId, CancellationToken ct)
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
            return (existing, PostUpdateOutcome.AlreadyDue);

        DateTimeOffset deadline = current.Post.Resolve(now.AddHours(current.CloseAfterHours));
        PostUpdateOutcome outcome = await SaveResolutionAsync(db, current.Post, ct);
        return (deadline, outcome);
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

        IOrderedQueryable<SylvanMailConversation> due = CurrentPosts(db)
            .Where(post => !post.Closed && post.ClosesAt <= now)
            .OrderBy(post => post.ClosesAt);

        await ForEachEligiblePostAsync(db, due, SyncAsync, ct);
    }

    public async Task MaintainAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IQueryable<SylvanMailConversation> pending = CurrentPosts(db)
            .Where(post => post.Status != null)
            .Where(post => post.Closed || post.ClosesAt == null || post.ClosesAt > now)
            .Where(post => post.StatusPending || (!post.Closed && (post.NextRefreshAt == null || post.NextRefreshAt <= now)));

        await ForEachEligiblePostAsync(db, pending, SyncAsync, ct);
    }

    public async Task RestoreOpenPostsAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IQueryable<SylvanMailConversation> open = CurrentPosts(db)
            .Where(post => post.Status != null && !post.Closed)
            .Where(post => post.ClosesAt == null || post.ClosesAt > now);

        await ForEachEligiblePostAsync(db, open, RestorePostAsync, ct);
    }

    public async Task AdoptExistingPostsAsync(SylvanMailSettings settings, CancellationToken ct)
    {
        var active = await forum.ActivePostsAsync(settings.GuildId, settings.ForumId, ct);
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        IQueryable<SylvanMailConversation> legacy = CurrentPosts(db)
            .Where(post => post.GuildId == settings.GuildId && post.ForumId == settings.ForumId)
            .Where(post => post.Status == null && active.Contains(post.ThreadId!.Value));

        await ForEachEligiblePostAsync(db, legacy, RestorePostAsync, ct);
    }

    internal async Task<PostUpdateOutcome> SyncAsync(BotDbContext db, SylvanMailConversation post, CancellationToken ct)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var close = post.ClosesAt <= now;
        var refresh = !close && (post.NextRefreshAt is null || post.NextRefreshAt <= now);
        PostUpdateOutcome outcome = await forum.SyncPostAsync(post, close, refresh, ct);

        if (outcome == PostUpdateOutcome.Missing)
            return outcome;

        post.Closed = close;
        post.StatusPending = outcome == PostUpdateOutcome.TagPending;

        if (refresh)
            post.NextRefreshAt = now.AddDays(1);

        await db.SaveChangesAsync(ct);
        return outcome;
    }

    private static BotCommandException NotMapped() => new BotCommandException("Use this command in a mapped post in the current ModMail forum.");

    private async Task<PostUpdateOutcome> SaveResolutionAsync(BotDbContext db, SylvanMailConversation post, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);

        try
        {
            return await SyncAsync(db, post, ct);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(exception, "ModMail could not update post {ThreadId}", post.ThreadId);
            return PostUpdateOutcome.Unconfirmed;
        }
    }

    private async Task<PostUpdateOutcome> RestorePostAsync(BotDbContext db, SylvanMailConversation post, CancellationToken ct)
    {
        if (post.Status is null)
            post.Unresolve();
        else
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
        var keys = await candidates
            .Select(post => new { post.Id, post.UserId })
            .ToArrayAsync(ct);

        foreach (var key in keys)
        {
            using IDisposable conversationLock = await locks.ConversationAsync(key.UserId, ct);

            try
            {
                // redo the eligibility query after waiting; incoming mail could cancel closure.
                SylvanMailConversation? post = await candidates.SingleOrDefaultAsync(item => item.Id == key.Id, ct);

                if (post is null)
                    continue;

                if (await update(db, post, ct) == PostUpdateOutcome.Missing)
                {
                    post.Retired = true;
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(exception, "ModMail maintenance failed for conversation {ConversationId}", key.Id);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}