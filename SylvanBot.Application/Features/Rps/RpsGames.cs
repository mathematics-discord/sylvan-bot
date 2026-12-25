using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Rps;

public sealed class RpsGames(IDbContextFactory<BotDbContext> contexts)
{
    public async Task<RpsPlayer> RatingAsync(ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.RpsPlayers.FindAsync([userId], ct) ?? new RpsPlayer { UserId = userId };
    }

    public async Task<IReadOnlyList<RpsPlayer>> LeaderboardAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.RpsPlayers
            .Where(player => player.Games >= RpsRules.LeaderboardMinimum)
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
        Move allegedPlay,
        DateTimeOffset submittedAt,
        CancellationToken ct) =>
        InSerializableTransactionAsync(
            async db =>
            {
                RpsPlayer? challenger = await db.RpsPlayers.FindAsync([challengerId], ct);

                RpsMatch match = new RpsMatch
                {
                    Id = id,
                    GuildId = guildId,
                    ChannelId = channelId,
                    ChallengerId = challengerId,
                    ChallengerName = name,
                    ChallengerMove = move,
                    AllegedPlay = allegedPlay,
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
                                                       SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_rps_matches",
                                                   })
                {
                    throw new BotCommandException("A choice has already been selected.", ex);
                }

                bool hasOpenChallenge = await db.RpsMatches
                    .AnyAsync(
                        rpsMatch => rpsMatch.Id != id
                            && rpsMatch.GuildId == guildId
                            && rpsMatch.ChallengerId == challengerId
                            && rpsMatch.Status == MatchStatus.Open
                            && rpsMatch.ExpiresAt > DateTimeOffset.UtcNow,
                        ct);

                return hasOpenChallenge ? throw new BotCommandException("You already have an open challenge.") : match;
            },
            ct);

    public async Task RecordMessageAsync(ulong id, ulong messageId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.RpsMatches
            .Where(match => match.Id == id && match.MessageId == null)
            .ExecuteUpdateAsync(update => update.SetProperty(match => match.MessageId, messageId), ct);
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
        CancellationToken ct,
        bool timeoutReply = false) =>
        InSerializableTransactionAsync(
            async db =>
            {
                RpsMatch? match = await db.RpsMatches.FindAsync([id], ct);

                if (match is null
                    || match.GuildId != guildId
                    || match.ChannelId != channelId
                    || (match.MessageId.HasValue && match.MessageId != messageId))
                    throw new BotCommandException("This challenge is unavailable.");

                switch (match.Status)
                {
                    case MatchStatus.Completed:
                        throw new BotCommandException("Someone got there first.");
                    case MatchStatus.Cancelled:
                        throw new BotCommandException("This challenge was cancelled.");
                    case MatchStatus.Expired:
                        throw new BotCommandException("This challenge has expired.");
                }

                bool expired = match.ExpiresAt <= DateTimeOffset.UtcNow;

                if (expired != timeoutReply)
                    throw new BotCommandException(expired ? "This challenge has expired." : "This challenge is still open.");

                if (!play.HasValue && match.ChallengerId != userId)
                    throw new BotCommandException("Only the challenger can cancel.");

                match.MessageId = messageId;

                if (play.HasValue)
                {
                    match.Status = MatchStatus.Completed;
                    RpsPlayer challenger = await GetOrAddPlayerAsync(db, match.ChallengerId, ct);
                    RpsPlayer opponent = await GetOrAddPlayerAsync(db, userId, ct);
                    match.Score(challenger, opponent, name, play.Value);
                }
                else
                    match.Status = MatchStatus.Cancelled;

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
            .Where(match => match.Status == MatchStatus.Open && match.MessageId == null && match.ExpiresAt <= DateTimeOffset.UtcNow)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(match => match.Status, MatchStatus.Expired)
                    .SetProperty(match => match.CardClosed, valueExpression: true),
                ct);

        return await pending
            .Where(match => match.MessageId != null)
            .Where(match => match.Status != MatchStatus.Open || match.ExpiresAt <= DateTimeOffset.UtcNow)
            .ToListAsync(ct);
    }

    public async Task MarkCardClosedAsync(ulong id, ulong? messageId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        await db.RpsMatches
            .Where(match => match.Id == id && match.MessageId == messageId)
            .ExecuteUpdateAsync(update => update.SetProperty(match => match.CardClosed, valueExpression: true), ct);
    }

    private static async Task<RpsPlayer> GetOrAddPlayerAsync(BotDbContext db, ulong userId, CancellationToken ct)
        => await db.RpsPlayers.FindAsync([userId], ct)
            ?? db.RpsPlayers.Add(new RpsPlayer { UserId = userId }).Entity;

    private static bool IsRetryable(Exception exception) => exception.GetBaseException() is
        PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected }
        or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_rps_players" };

    private async Task<RpsMatch> InSerializableTransactionAsync(Func<BotDbContext, Task<RpsMatch>> operation, CancellationToken ct)
    {
        const int maxAttempts = 5;

        for (int attempt = 1;; attempt++)
            try
            {
                await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                RpsMatch match = await operation(db);
                await transaction.CommitAsync(ct);
                return match;
            }
            catch (Exception ex) when (attempt < maxAttempts && IsRetryable(ex))
            {
                await Task.Delay(Random.Shared.Next(minValue: 15, maxValue: 40) * attempt, ct);
            }
    }
}