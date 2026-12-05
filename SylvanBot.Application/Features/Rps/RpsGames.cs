using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Rps;

public sealed class RpsGames(IDbContextFactory<BotDbContext> contexts)
{
    public async Task<RpsPlayer> RatingAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.RpsPlayers.FindAsync([guildId, userId], ct)
               ?? new RpsPlayer { GuildId = guildId, UserId = userId };
    }

    public async Task<IReadOnlyList<RpsPlayer>> LeaderboardAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.RpsPlayers
            .Where(player => player.GuildId == guildId && player.Games >= RpsRules.LeaderboardMinimum)
            .OrderByDescending(player => player.Rating)
            .ThenBy(player => player.UserId)
            .ToListAsync(ct);
    }

    public Task<RpsMatch> OpenAsync(
        ulong id,
        ulong guildId,
        ulong channelId,
        ulong challengerId,
        string name,
        Move move,
        DateTimeOffset submittedAt,
        CancellationToken ct) =>
        InSerializableTransactionAsync(
            async db =>
            {
                var hasOpenChallenge = await db.RpsMatches
                    .AnyAsync(
                        match => match.GuildId == guildId
                                 && match.ChallengerId == challengerId
                                 && match.Status == MatchStatus.Open
                                 && match.ExpiresAt > DateTimeOffset.UtcNow,
                        ct);

                if (hasOpenChallenge)
                    throw new BotCommandException("You already have an open challenge.");

                RpsPlayer? challenger = await db.RpsPlayers.FindAsync([guildId, challengerId], ct);

                RpsMatch match = new RpsMatch
                {
                    Id = id,
                    GuildId = guildId,
                    ChannelId = channelId,
                    ChallengerId = challengerId,
                    ChallengerName = name,
                    ChallengerMove = move,
                    OpeningRating = challenger?.Rating ?? RpsRules.InitialRating,
                    ExpiresAt = submittedAt + RpsMatch.Lifetime,
                };

                db.RpsMatches.Add(match);

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                                   {
                                                       SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_rps_matches"
                                                   })
                {
                    throw new BotCommandException("You already used this move picker.", ex);
                }

                return match;
            },
            ct);

    public async Task RecordMessageAsync(ulong id, ulong messageId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.RpsMatches
            .Where(match => match.Id == id && match.MessageId == null)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(match => match.MessageId, messageId)
                    .SetProperty(match => match.CardClosed, false),
                ct);
    }

    public async Task DiscardUnpublishedAsync(ulong id, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.RpsMatches
            .Where(match => match.Id == id && match.Status == MatchStatus.Open && match.MessageId == null)
            .ExecuteDeleteAsync(ct);
    }

    public Task<RpsMatch> RespondAsync(
        ulong id,
        ulong guildId,
        ulong channelId,
        ulong messageId,
        ulong userId,
        string name,
        Optional<Move> play,
        CancellationToken ct) =>
        InSerializableTransactionAsync(
            async db =>
            {
                IQueryable<RpsMatch> card = db.RpsMatches
                    .Where(match => match.Id == id
                                    && match.GuildId == guildId
                                    && match.ChannelId == channelId
                                    && (match.MessageId == null || match.MessageId == messageId));

                var playing = play.HasValue;
                MatchStatus status = playing ? MatchStatus.Completed : MatchStatus.Cancelled;

                var claimed = await card
                    .Where(match => match.Status == MatchStatus.Open && match.ExpiresAt > DateTimeOffset.UtcNow)
                    .Where(match => playing ? match.ChallengerId != userId : match.ChallengerId == userId)
                    .ExecuteUpdateAsync(
                        update => update
                            .SetProperty(match => match.Status, status)
                            .SetProperty(match => match.MessageId, messageId),
                        ct);

                RpsMatch match = await card.SingleOrDefaultAsync(ct)
                                 ?? throw new BotCommandException("This challenge is unavailable.");

                if (claimed == 0)
                {
                    throw new BotCommandException(
                        match.Status switch
                        {
                            MatchStatus.Completed => "Someone got there first.",
                            MatchStatus.Cancelled => "This challenge was cancelled.",
                            MatchStatus.Expired => "This challenge has expired.",
                            _ when match.ExpiresAt <= DateTimeOffset.UtcNow => "This challenge has expired.",
                            _ when playing => "You cannot play your own challenge.",
                            _ => "Only the challenger can cancel.",
                        });
                }

                if (!playing)
                    return match;

                RpsPlayer challenger = await GetOrAddPlayerAsync(db, guildId, match.ChallengerId, ct);
                RpsPlayer opponent = await GetOrAddPlayerAsync(db, guildId, userId, ct);
                match.Score(challenger, opponent, name, play.Value);
                await db.SaveChangesAsync(ct);
                return match;
            },
            ct);

    public async Task<IReadOnlyList<RpsMatch>> PendingCardsAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        IQueryable<RpsMatch> pending = db.RpsMatches
            .Where(match => !match.CardClosed);

        await pending
            .Where(match => match.Status == MatchStatus.Open && match.ExpiresAt <= DateTimeOffset.UtcNow)
            .ExecuteUpdateAsync(update => update.SetProperty(match => match.Status, MatchStatus.Expired), ct);

        return await pending
            .Where(match => match.Status != MatchStatus.Open)
            .Where(match => match.MessageId != null || match.NextSearchAt == null || match.NextSearchAt <= DateTimeOffset.UtcNow)
            .ToListAsync(ct);
    }

    public async Task DeferCardSearchAsync(RpsMatch match, CancellationToken ct)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var delayMinutes = Math.Clamp((now - match.ExpiresAt).TotalMinutes, 1, 60);
        DateTimeOffset nextSearch = now.AddMinutes(delayMinutes);

        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.RpsMatches
            .Where(row => row.Id == match.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.NextSearchAt, nextSearch), ct);
    }

    public async Task MarkCardClosedAsync(ulong id, ulong? messageId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.RpsMatches
            .Where(match => match.Id == id && match.MessageId == messageId)
            .ExecuteUpdateAsync(update => update.SetProperty(match => match.CardClosed, true), ct);
    }

    private static async Task<RpsPlayer> GetOrAddPlayerAsync(BotDbContext db, ulong guildId, ulong userId, CancellationToken ct)
        => await db.RpsPlayers.FindAsync([guildId, userId], ct)
           ?? db.RpsPlayers.Add(new RpsPlayer { GuildId = guildId, UserId = userId }).Entity;

    private async Task<RpsMatch> InSerializableTransactionAsync(Func<BotDbContext, Task<RpsMatch>> operation, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(Random.Shared.Next(15, 40) * attempt, ct);

            try
            {
                await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                RpsMatch match = await operation(db);
                await transaction.CommitAsync(ct);
                return match;
            }
            catch (Exception ex) when (ex.GetBaseException() is PostgresException)
            {
                // read fresh match and rating rows on retry.
            }
        }

        throw new BotCommandException("Another RPS action kept getting there first. Please try again.");
    }
}