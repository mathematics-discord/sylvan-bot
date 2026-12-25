using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class MailCases(IDbContextFactory<BotDbContext> contexts)
{
    internal const string Unmapped = "Use this command in a mapped post in the current ModMail forum.";

    public async Task<Optional<SylvanMailConversation>> FindAsync(SylvanMailSettings settings, ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.SylvanMailConversations
            .AsNoTracking()
            .Where(post => post.GuildId == settings.GuildId && post.ForumId == settings.ForumId)
            .SingleOrDefaultAsync(post => !post.Retired && post.UserId == userId, ct);
    }

    // The mailbox gate owns this detached row from lookup through mapping.
    public async Task<SylvanMailConversation> ReserveAsync(
        SylvanMailSettings settings,
        ulong userId,
        Optional<SylvanMailConversation> unstarted,
        CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        if (unstarted.TryGet(out SylvanMailConversation? post))
            db.Attach(post);
        else
        {
            post = new SylvanMailConversation { GuildId = settings.GuildId, ForumId = settings.ForumId, UserId = userId };
            db.Add(post);
        }

        post.ReceiveMail();
        post.CreationStarted = true;
        await db.SaveChangesAsync(ct);
        return post;
    }

    public async Task RecordThreadAsync(SylvanMailConversation post, ulong threadId, bool pending, DateTimeOffset? refresh, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        db.Attach(post);
        post.ReceiveMail();
        post.ThreadId = threadId;
        post.StatusPending = pending;
        post.NextRefreshAt = refresh;
        await db.SaveChangesAsync(ct);
    }

    public async Task ClearReservationAsync(Guid id, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.SylvanMailConversations
            .Where(item => item.Id == id && item.ThreadId == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.CreationStarted, valueExpression: false), ct);
    }

    public async Task RetireAsync(Guid id, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.SylvanMailConversations
            .Where(item => item.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Retired, valueExpression: true), ct);
    }

    public async Task<bool> ReceiveAsync(SylvanMailConversation post, bool needsReopen, CancellationToken ct)
    {
        if (!post.NeedsUpdate(needsReopen))
            return false;

        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        db.Attach(post);
        bool ping = post.ReceiveMail(needsReopen);
        await db.SaveChangesAsync(ct);
        return ping;
    }

    public async Task<MailRead> MarkReadAsync(ulong guildId, ulong forumId, ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        SylvanMailConversation? post = await db.SylvanMailConversations
            .Where(item => !item.Retired && item.GuildId == guildId && item.ForumId == forumId)
            .SingleOrDefaultAsync(item => item.ThreadId == threadId, ct);

        MailRead read = MailRead.Apply(post);

        if (read.Changed.HasValue)
            await db.SaveChangesAsync(ct);

        return read;
    }

    public async Task<ulong> RecipientAsync(ulong guildId, ulong forumId, ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.SylvanMailConversations
                .Where(item => !item.Retired && item.GuildId == guildId && item.ForumId == forumId && item.ThreadId == threadId)
                .Select(item => (ulong?)item.UserId)
                .SingleOrDefaultAsync(ct)
            ?? throw new BotCommandException("The conversation is no longer mapped to this post.");
    }

    public async Task<(SylvanMailConversation Post, bool AlreadyDue)> ResolveAsync(ulong threadId, bool resolve, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        if (await (from post in db.SylvanMailConversations
                    join settings in db.SylvanMailSettings on new { post.GuildId, post.ForumId } equals new { settings.GuildId, settings.ForumId }
                    where !post.Retired && post.ThreadId == threadId
                    select new { Post = post, settings.CloseAfterHours })
                .SingleOrDefaultAsync(ct) is not { } current)
            throw new BotCommandException(Unmapped);

        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (resolve && current.Post.ClosesAt <= now)
            return (current.Post, true);

        if (resolve)
            current.Post.Resolve(now.AddHours(current.CloseAfterHours));
        else
            current.Post.Unresolve();

        await db.SaveChangesAsync(ct);
        return (current.Post, false);
    }

    public async Task<Optional<(ulong ForumId, ulong ThreadId)>> TicketPostAsync(Ticket ticket, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        if (await CurrentPosts(db)
                .Where(post => post.GuildId == ticket.GuildId && post.UserId == ticket.SubjectUserId)
                .Select(post => new { post.ForumId, post.ThreadId })
                .SingleOrDefaultAsync(ct) is { } mapped)
            return (mapped.ForumId, mapped.ThreadId!.Value);

        return default;
    }

    public async Task<Guid[]> CandidatesAsync(MailMaintenance work, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await Candidates(db, work, DateTimeOffset.UtcNow)
            .Select(post => post.Id)
            .ToArrayAsync(ct);
    }

    public async Task<Optional<SylvanMailConversation>> EligibleAsync(MailMaintenance work, Guid id, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await Candidates(db, work, DateTimeOffset.UtcNow)
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id, ct);
    }

    public async Task RecordSyncAsync(SylvanMailConversation post, bool closed, bool pending, DateTimeOffset? next, CancellationToken ct)
    {
        if (post.Closed == closed && post.StatusPending == pending && post.NextRefreshAt == next)
            return;

        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        db.Attach(post);
        post.Closed = closed;
        post.StatusPending = pending;
        post.NextRefreshAt = next;
        await db.SaveChangesAsync(ct);
    }

    public async Task<Optional<List<OpeningTicket>>> OpeningTicketsAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.TicketConfigurations
            .Where(config => config.GuildId == guildId && config.Enabled && config.DestinationChannelId != null)
            .Select(config => db.Tickets
                .Where(ticket => ticket.GuildId == config.GuildId && ticket.SubjectUserId == userId)
                .OrderByDescending(ticket => ticket.CreatedAtUtc)
                .ThenByDescending(ticket => ticket.Id)
                .Take(11)
                .Select(ticket => new OpeningTicket(
                    ticket.Number,
                    ticket.Hidden,
                    ticket.Action,
                    ticket.ModeratorUserId,
                    ticket.Publications
                        .Where(copy => !ticket.Hidden && copy.Current && !copy.Removed)
                        .Select(copy => new TicketMessage(copy.ChannelId, copy.MessageId))
                        .FirstOrDefault()))
                .ToList())
            .SingleOrDefaultAsync(ct);
    }

    internal static IQueryable<SylvanMailConversation> CurrentPosts(BotDbContext db) =>
        db.SylvanMailConversations
            .Where(post => !post.Retired && post.ThreadId != null)
            .Where(post => db.SylvanMailSettings.Any(settings => settings.GuildId == post.GuildId && settings.ForumId == post.ForumId));

    private static IQueryable<SylvanMailConversation> Candidates(BotDbContext db, MailMaintenance work, DateTimeOffset now)
    {
        IQueryable<SylvanMailConversation> managed = CurrentPosts(db)
            .Where(post => post.Status != null && post.Status != SylvanMailStatus.LegacyUnresolved);

        if (work == MailMaintenance.Close)
            return managed
                .Where(post => !post.Closed && post.ClosesAt <= now)
                .OrderBy(post => post.ClosesAt);

        return managed
            .Where(post => post.Closed || post.ClosesAt == null || post.ClosesAt > now)
            .Where(post => post.StatusPending || (!post.Closed && (post.NextRefreshAt == null || post.NextRefreshAt <= now)));
    }
}