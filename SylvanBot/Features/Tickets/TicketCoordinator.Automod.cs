using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Automod;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;
using static System.StringComparison;

namespace SylvanBot.Features.Tickets;

// ReSharper disable once ClassNeverInstantiated.Global
public sealed partial class TicketCoordinator
{
    // The issuance row retains the original rule, message, reason and requested deadline.
    // Once correlated, the ticket alone controls changes and expiry.
    internal async Task RecoverAutomodBansAsync(CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        List<Guid> due = await db.AutomodBans
            .AsNoTracking()
            .Where(op => op.NextCheckAt <= now
                         && (op.Status == "Active"
                             || op.Status == "Pending"
                             || op.Status == "Removing"))
            .OrderBy(op => op.NextCheckAt)
            .Select(op => op.Id)
            .Take(100)
            .ToListAsync(token);

        foreach (Guid id in due)
            try
            {
                await using BotDbContext work = await contexts.CreateDbContextAsync(token);
                await ReconcileAutomodBanAsync(work, id, token);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.Warning("Automod ban {OperationId} awaits ticket reconciliation ({FailureType})", id, e.GetType().Name);
            }
    }

    private async Task ReconcileAutomodBanAsync(BotDbContext db, Guid id, CancellationToken token)
    {
        AutomodBan op = await db.AutomodBans.SingleAsync(value => value.Id == id, token);
        TicketConfiguration? config = await db.TicketConfigurations.SingleOrDefaultAsync(value => value.GuildId == op.GuildId, token);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset from = op.CheckedAt;

        if (now - from >= TimeSpan.FromDays(45))
        {
            op.Status = "Suspended";

            Ticket? uncertain = await db.Tickets
                .Where(ticket => ticket.GuildId == op.GuildId && ticket.SourceAuditId == op.AuditId)
                .SingleOrDefaultAsync(ticket => ticket.Action == TicketAction.Ban && ticket.Status == TicketStatus.Active, token);

            if (uncertain is not null)
                uncertain.ExpirySuspended = true;

            await db.SaveChangesAsync(token);
            logger.Warning("Automod ban {OperationId} has an audit gap and requires review", id);
            return;
        }

        ImmutableArray<ModerationAuditChange> observations = await boundary.ReadAuditAsync(op.GuildId, from.AddMinutes(-10), token);

        ModerationAuditChange[] changes = observations
            .Where(o => o.Action == TicketAction.Ban && o.SubjectUserId == op.UserId)
            .ToArray();

        if (op.AuditId == 0)
        {
            ModerationAuditChange[] matches = changes
                .Where(o => !o.Removed
                            && o.ModeratorUserId == client.CurrentUser.Id
                            && o.CreatedAtUtc >= op.RequestedAt.AddSeconds(-1)
                            && o.CreatedAtUtc <= op.RequestedAt.AddMinutes(5)
                            && string.Equals(o.Reason, op.Reason, Ordinal))
                .ToArray();

            if (matches.Length != 1)
            {
                if (matches.Length > 1 || now - op.RequestedAt > TimeSpan.FromMinutes(15))
                {
                    op.Status = "Suspended";
                    logger.Warning("Automod ban {OperationId} has no unique matching ban audit and requires review", id);
                }

                op.NextCheckAt = now.AddSeconds(30);
                await db.SaveChangesAsync(token);
                return;
            }

            op.AuditId = matches[0].AuditId;
        }

        Ticket? ticket = await db.Tickets.SingleOrDefaultAsync(
            candidateTicket => candidateTicket.GuildId == op.GuildId
                               && candidateTicket.Action == TicketAction.Ban
                               && candidateTicket.SourceAuditId == op.AuditId,
            token);

        if (config is null)
        {
            config = new TicketConfiguration { GuildId = op.GuildId, CaptureFromUtc = op.RequestedAt };
            db.TicketConfigurations.Add(config);
        }
        else
        {
            config.CaptureFromUtc ??= op.RequestedAt;
        }

        if (ticket is null)
        {
            ticket = new Ticket
            {
                GuildId = op.GuildId,
                SubjectUserId = op.UserId,
                ModeratorUserId = client.CurrentUser.Id,
                Action = TicketAction.Ban,
                CreatedAtUtc = SnowflakeUtils.FromSnowflake(op.AuditId),
                ReminderExempt = true,
                SourceAuditId = op.AuditId,
                LastAuditId = op.AuditId,
                AuditReason = op.Reason,
            };

            ticket.Initialise(op.Reason, seconds: null);
            db.Tickets.Add(ticket);
        }

        if (ticket.SubjectUserId != op.UserId)
            throw new InvalidOperationException("The correlated audit belongs to another subject.");

        if (ticket.IsActiveBan
            && ticket.DurationSeconds is null
            && ticket.ModificationHistory.All(h => h.Action != TicketHistoryAction.SetDuration)
            && op.ExpiresAtUtc is { } deadline)

            ticket.SetDuration(Math.Max(1, (long)Math.Ceiling((deadline - ticket.CreatedAtUtc).TotalSeconds)), null, deadline);

        // Unbans still end existing tickets when capture is disabled.
        ModerationAuditChange? later = changes.FirstOrDefault(o => o.Removed && o.AuditId > ticket.LastAuditId);

        if (later is not null && ticket.IsActiveBan)
        {
            var ours = ticket.Pending is { } p && later.OperationId.TryGet(out Guid tag) && tag == p.Id;
            ticket.End(ours ? TicketStatus.Expired : TicketStatus.Reverted);
            ticket.Pending = null;
            ticket.LastAuditId = later.AuditId;
        }

        op.Status = "TicketOwned";
        op.NextCheckAt = now.AddSeconds(30);
        op.CheckedAt = now;
        await db.SaveChangesAsync(token);
    }
}