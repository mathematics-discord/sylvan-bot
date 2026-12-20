using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Polls;

public sealed class PollService(IDbContextFactory<BotDbContext> contexts, TimeProvider clock)
{
    public async Task<StaffPoll> CreateAsync(
        ulong guildId,
        ulong channelId,
        ulong messageId,
        ulong authorId,
        string question,
        PollType type,
        DateTimeOffset publishedAt,
        TimeSpan duration,
        CancellationToken ct)
    {
        StaffPoll poll = new StaffPoll
        {
            GuildId = guildId,
            ChannelId = channelId,
            MessageId = messageId,
            AuthorId = authorId,
            Question = question,
            Type = type,
            CreatedAt = publishedAt,
            EndsAt = publishedAt + duration,
        };

        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        db.Polls.Add(poll);
        await db.SaveChangesAsync(ct);

        return poll;
    }

    public async Task<StaffPoll> GetAsync(ulong guildId, ulong messageId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        return await LoadAsync(db.Polls.AsNoTracking(), guildId, messageId, ct);
    }

    public async Task<StaffPoll> VoteAsync(
        ulong guildId,
        ulong messageId,
        ulong userId,
        PollChoice choice,
        Optional<string> comment,
        CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        StaffPoll poll = await LoadAsync(db.Polls, guildId, messageId, ct);
        poll.CastVote(userId, choice, comment, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);

        return poll;
    }

    public async Task<IReadOnlyList<StaffPoll>> GetOpenAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.Polls
            .AsNoTracking()
            .Where(poll => poll.Status == PollStatus.Open)
            .ToArrayAsync(ct);
    }

    public async Task SaveStatusAsync(StaffPoll poll, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.Polls
            .Where(row => row.Id == poll.Id && row.GuildId == poll.GuildId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, poll.Status), ct);
    }

    private static async Task<StaffPoll> LoadAsync(IQueryable<StaffPoll> polls, ulong guildId, ulong messageId, CancellationToken ct) =>
        await polls
            .Include(poll => poll.Votes)
            .SingleOrDefaultAsync(poll => poll.GuildId == guildId && poll.MessageId == messageId && poll.Status != PollStatus.Deleted, ct)
        ?? throw new BotCommandException("This poll no longer exists.");
}