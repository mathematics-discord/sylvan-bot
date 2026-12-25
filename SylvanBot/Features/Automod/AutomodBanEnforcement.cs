using System.Linq.Expressions;
using Discord.Net;
using Discord.Rest;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Automod;
using SylvanBot.Application.Infrastructure.Data;
using static System.Net.HttpStatusCode;

namespace SylvanBot.Features.Automod;

public sealed class AutomodBanEnforcement(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contexts,
    AutomodRuntime runtime,
    TimeProvider clock,
    ILogger logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(initialCount: 1, maxCount: 1);

    /// <summary>
    /// Persists one AutoMod operation before requesting a ban. An uncertain request remains available for audit
    /// reconciliation.
    /// </summary>
    /// <param name="guildId">Guild whose rules matched.</param>
    /// <param name="userId">Account subject to enforcement.</param>
    /// <param name="messageId">Offending message ID, absent for a naming submission.</param>
    /// <param name="rule">Winning Ban rule including its duration.</param>
    /// <param name="reason">Audit reason identifying the source without quoting a submitted name.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <param name="interactionId">Naming submission ID, absent for a message.</param>
    /// <returns>Whether the ban was applied, already covered, skipped, rejected, or remains uncertain.</returns>
    public async Task<AutomodOutcome> BanAsync(
        ulong guildId,
        ulong userId,
        ulong? messageId,
        AutomodRule rule,
        string reason,
        CancellationToken ct,
        ulong? interactionId = null)
    {
        if (messageId.HasValue == interactionId.HasValue)
            throw new ArgumentException("An AutoMod ban requires exactly one source.");

        DotNext.Optional<long> seconds = rule.DurationSeconds is { } duration ? new DotNext.Optional<long>(duration) : default;
        DotNext.Optional<DateTimeOffset> expiry = AutomodDuration.BanExpiry(seconds, clock.GetUtcNow());

        await _gate.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

            bool outstanding = await db.AutomodBans
                .AnyAsync(OutstandingBanFor(guildId, userId), ct);

            RestGuild guild = await client.Rest.GetGuildAsync(guildId, Options(ct));

            if (await guild.GetBanAsync(userId, Options(ct)) is not null)
                return AutomodOutcome.Covered;

            // An earlier request may still be in flight or awaiting its audit entry.
            if (outstanding)
                return AutomodOutcome.Uncertain;

            if (!runtime.IsEnabled(guildId))
                return AutomodOutcome.Skipped;

            DateTimeOffset now = clock.GetUtcNow();

            AutomodBan operation = new AutomodBan
            {
                Id = Guid.NewGuid(),
                GuildId = guildId,
                UserId = userId,
                MessageId = messageId,
                InteractionId = interactionId,
                RuleId = rule.Id,
                RequestedAt = now,
                ActionReason = reason,
                CheckedAt = now,
                NextCheckAt = now.AddSeconds(30),
                LastAttemptAt = now,
                ExpiresAt = expiry,
            };

            db.AutomodBans.Add(operation);
            await db.SaveChangesAsync(ct);

            try
            {
                await guild.AddBanAsync(userId, pruneDays: 0, operation.Reason, Options(ct));
                return AutomodOutcome.Applied;
            }
            catch (HttpException ex) when (ex.HttpCode is BadRequest or Forbidden or NotFound)
            {
                operation.Status = "Rejected";
                await db.SaveChangesAsync(ct);

                logger.Warning(
                    "Automod ban rejected in guild {GuildId}, user {UserId}, operation {OperationId}: {Code}",
                    guildId,
                    userId,
                    operation.Id,
                    ex.DiscordCode);

                return AutomodOutcome.Failed;
            }
            catch (Exception ex)
            {
                // Leave the pending operation for ticket audit reconciliation. Never issue a second ban here.
                logger.Warning("Automod ban {OperationId} awaiting reconciliation ({FailureType})", operation.Id, ex.GetType().Name);
                return AutomodOutcome.Uncertain;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private static Expression<Func<AutomodBan, bool>> OutstandingBanFor(ulong guildId, ulong userId) =>
        value => value.GuildId == guildId
            && value.UserId == userId
            && (value.Status == "Pending" || value.Status == "Active" || value.Status == "Removing");

    private static RequestOptions Options(CancellationToken ct) => new RequestOptions { CancelToken = ct, RetryMode = RetryMode.AlwaysFail };
}