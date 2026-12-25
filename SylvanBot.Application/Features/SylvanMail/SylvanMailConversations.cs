using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailConversations(ISylvanMailForum forum, SylvanMailLifecycle lifecycle)
{
    public async Task<(ulong ThreadId, bool NewPost, bool Ping)> ReceiveAsync(
        BotDbContext db,
        SylvanMailSettings settings,
        SylvanMailMessage message,
        CancellationToken ct)
    {
        SylvanMailConversation? post = await db.SylvanMailConversations
            .Where(item => item.GuildId == settings.GuildId && item.ForumId == settings.ForumId && !item.Retired)
            .SingleOrDefaultAsync(item => item.UserId == message.AuthorId, ct);

        if (post?.ThreadId is { } existing)
        {
            bool becameUnread = post.ReceiveMail();

            if (db.ChangeTracker.HasChanges())
                await db.SaveChangesAsync(ct);

            if (await lifecycle.SyncAsync(db, post, ct) is not PostUpdateOutcome.Missing)
                return (existing, NewPost: false, Ping: becameUnread);

            post.Retired = true;
            await db.SaveChangesAsync(ct);
            post = null;
        }

        if (post is null)
        {
            post = new SylvanMailConversation { GuildId = settings.GuildId, ForumId = settings.ForumId, UserId = message.AuthorId };
            db.SylvanMailConversations.Add(post);
        }

        post.ReceiveMail();

        if (post.CreationStarted)
        {
            post.ThreadId = await forum.RecoverPostAsync(post, ct);
            await db.SaveChangesAsync(ct);

            if (await lifecycle.SyncAsync(db, post, ct) is PostUpdateOutcome.Missing)
                throw new BotCommandException("The recovered post disappeared before relay. This message was not sent.");
        }
        else
        {
            post.CreationStarted = true;
            await db.SaveChangesAsync(ct);

            try
            {
                (post.ThreadId, post.StatusPending) = await forum.CreatePostAsync(post, settings.RoleId, message.Username, ct);
            }
            catch (Exception error) when (error is not SylvanMailUnconfirmedException)
            {
                // Only an attempted write without a definite response needs reconciliation.
                post.CreationStarted = false;
                await db.SaveChangesAsync(CancellationToken.None);
                throw;
            }

            post.NextRefreshAt = DateTimeOffset.UtcNow.AddDays(1);
            await db.SaveChangesAsync(ct);
        }

        return (post.ThreadId.Value, NewPost: true, Ping: false);
    }

    internal static IQueryable<SylvanMailConversation> CurrentPosts(BotDbContext db) =>
        db.SylvanMailConversations
            .Where(item => item.ThreadId != null && !item.Retired)
            .Where(item => db.SylvanMailSettings.Any(settings => settings.GuildId == item.GuildId && settings.ForumId == item.ForumId));
}