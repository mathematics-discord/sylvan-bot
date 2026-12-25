using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SylvanBot.Application.Infrastructure.Data;
using static SylvanBot.Application.Features.SylvanMail.SylvanMailConversations;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailSilences(
    IDbContextFactory<BotDbContext> contexts,
    ISylvanMailDiscord discord,
    SylvanMailLifecycle lifecycle,
    SylvanMailLocks locks,
    ILogger<SylvanMailSilences> logger)
{
    public const int ReasonLimit = 1850;

    public const string RestoredMessage =
        "Your ModMail access has been re-instated. Messages you send will now be delivered to the Moderation Team as usual.";

    public static string SilenceMessage(DateTimeOffset expiresAt, Optional<string> reason)
    {
        string text = $"You have been temporarily prevented from sending messages to ModMail. This will expire <t:{expiresAt.ToUnixTimeSeconds()
        }:R>.";

        return reason.TryGet(out string? body) && !string.IsNullOrWhiteSpace(body)
            ? $"{text}\n\nThe reason for this is as follows:\n\n{body.Trim()}"
            : text;
    }

    public static string ExpiredMessage(ulong userId) => $"<@{userId}>'s ModMail silence has expired. They can send messages again.";

    // Commands already hold the mailbox lock, as do inbound delivery and each expiry below.
    public async Task<(ulong UserId, DateTimeOffset ExpiresAt, bool Notified)> SilenceAsync(
        ulong threadId,
        string duration,
        Optional<string> reason,
        CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        SylvanMailConversation post = await RequirePostAsync(db, threadId, ct);
        SylvanMailSilence? silence = await PendingAsync(db, post, ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset expiry = SylvanMailSilence.ParseExpiry(duration, now);

        if (silence is not null && silence.ExpiresAt <= now)
        {
            // Finish a previous expiry before announcing a new restriction between maintenance passes.
            await RestoreAsync(db, silence, post, now, ct);
            silence = null;
            now = DateTimeOffset.UtcNow;
            expiry = SylvanMailSilence.ParseExpiry(duration, now);
        }

        if (silence is null)
            db.SylvanMailSilences.Add(
                new SylvanMailSilence
                {
                    GuildId = post.GuildId, UserId = post.UserId, StartedAt = now, ExpiresAt = expiry,
                });
        else
            silence.ExpiresAt = expiry;

        await db.SaveChangesAsync(ct);
        bool notified = await NotifyUserAsync(post.UserId, SilenceMessage(expiry, reason), ct);
        return (post.UserId, expiry, notified);
    }

    public async Task<(ulong UserId, bool Notified, bool PostUpdated)> UnsilenceAsync(ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        SylvanMailConversation post = await RequirePostAsync(db, threadId, ct);
        SylvanMailSilence? silence = await PendingAsync(db, post, ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (silence is null || silence.ExpiresAt <= now)
            throw new BotCommandException($"<@{post.UserId}> can already send messages to ModMail.");

        (bool notified, bool updated) = await RestoreAsync(db, silence, post, now, ct);
        return (post.UserId, notified, updated);
    }

    public async Task ExpireDueAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IQueryable<SylvanMailSilence> due = db.SylvanMailSilences
            .Where(item => item.EndedAt == null && item.ExpiresAt <= now);

        Guid[] ids = await due
            .Select(item => item.Id)
            .ToArrayAsync(ct);

        foreach (Guid id in ids)
        {
            using IDisposable mailbox = await locks.MailboxAsync(ct);

            try
            {
                // A command may have extended or ended the silence while we waited.
                SylvanMailSilence? silence = await due.SingleOrDefaultAsync(item => item.Id == id, ct);

                if (silence is null)
                    continue;

                SylvanMailConversation? post = await CurrentPosts(db)
                    .SingleOrDefaultAsync(item => item.GuildId == silence.GuildId && item.UserId == silence.UserId, ct);

                await RestoreAsync(db, silence, post, now, ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("ModMail silence expiry failed for {Id}: {Error}", id, exception.GetType().Name);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task<SylvanMailConversation> RequirePostAsync(BotDbContext db, ulong threadId, CancellationToken ct) =>
        await CurrentPosts(db)
            .SingleOrDefaultAsync(item => item.ThreadId == threadId, ct)
        ?? throw new BotCommandException("Use this command in a mapped post in the current ModMail forum.");

    private static Task<SylvanMailSilence?> PendingAsync(BotDbContext db, SylvanMailConversation post, CancellationToken ct) =>
        db.SylvanMailSilences
            .Where(item => item.GuildId == post.GuildId && item.UserId == post.UserId)
            .SingleOrDefaultAsync(item => item.EndedAt == null, ct);

    private async Task<(bool Notified, bool PostUpdated)> RestoreAsync(
        BotDbContext db,
        SylvanMailSilence silence,
        SylvanMailConversation? post,
        DateTimeOffset now,
        CancellationToken ct)
    {
        bool automatic = silence.ExpiresAt <= now;
        silence.End(now);
        bool updated = true;

        if (post?.ReopenIfClosed(now) == true)
        {
            PostUpdateOutcome outcome = await lifecycle.SaveResolutionAsync(db, post, ct);
            updated = outcome.Value is PostUpdateOutcome.Updated;

            if (!updated)
                logger.LogWarning("Could not confirm reopening ModMail post {ThreadId} on restoration", post.ThreadId);
        }
        else
            await db.SaveChangesAsync(ct);

        bool notified = await NotifyUserAsync(silence.UserId, RestoredMessage, ct);

        if (automatic && post?.ThreadId is { } threadId)
            try
            {
                SylvanMailDestination thread = new SylvanMailDestination(SylvanMailDestinationKind.StaffThread, threadId);
                await discord.SendTextAsync(thread, ExpiredMessage(silence.UserId), ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("ModMail expiry notice failed in {ThreadId}: {Error}", threadId, exception.GetType().Name);
            }

        return (notified, updated);
    }

    private async Task<bool> NotifyUserAsync(ulong userId, string text, CancellationToken ct)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            ulong channelId = await discord.OpenDmAsync(userId, timeout.Token);
            SylvanMailDestination dm = new SylvanMailDestination(SylvanMailDestinationKind.MemberDm, channelId);
            await discord.SendTextAsync(dm, text, timeout.Token);
            return true;
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("ModMail access notice failed for {UserId}: {Error}", userId, exception.GetType().Name);
            return false;
        }
    }
}