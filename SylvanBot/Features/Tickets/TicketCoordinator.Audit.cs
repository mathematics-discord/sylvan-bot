using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.Tickets;

// ReSharper disable once ClassNeverInstantiated.Global
public sealed partial class TicketCoordinator
{
    private static async Task CreateAuditTicketAsync(
        BotDbContext db,
        ModerationAuditChange observation,
        Func<ulong, Task<bool>> resolveReviewPermissionAsync)
    {
        TicketDetails details = ReadDetails(observation);

        var duration = details.HasDuration ? details.DurationSeconds : null;

        DateTimeOffset? expiry = observation.Timeout.TryGet(out DateTimeOffset until)
            ? until
            : null;

        if (expiry is { } end)
            duration = Math.Max(1, (long)Math.Ceiling((end - observation.CreatedAtUtc).TotalSeconds));

        if (observation.Action == TicketAction.Kick)
            duration = null;

        Ticket ticket = new Ticket
        {
            GuildId = observation.GuildId,
            Action = observation.Action,
            RoleId = observation.RoleId,
            SubjectUserId = observation.SubjectUserId,
            ModeratorUserId = observation.ModeratorUserId,
            CreatedAtUtc = observation.CreatedAtUtc,
            SourceAuditId = observation.AuditId,
            LastAuditId = observation.AuditId,
            AuditReason = observation.Reason,
            ReminderExempt = observation.ModeratorIsBot,
        };

        ticket.Initialise(details.Comment ?? string.Empty, duration, expiry);
        var canReview = !observation.RequiresApproval && await resolveReviewPermissionAsync(observation.ModeratorUserId);
        ticket.AcceptCreation(canReview, observation.RequiresApproval);
        db.Tickets.Add(ticket);
    }

    private static TicketDetails ReadDetails(ModerationAuditChange observation)
    {
        var reason = observation.Reason;

        if (observation.ModeratorIsBot)
            return TicketDetails.ParseFields(duration: null, string.IsNullOrWhiteSpace(reason) ? "No reason attached to the audit log." : reason);

        try
        {
            TicketDetails details = string.IsNullOrWhiteSpace(reason)
                ? TicketDetails.ParseFields(duration: null, comment: null)
                : TicketDetails.ParseReply(reason);

            if (details.HasDuration)
                _ = details.Expiry(observation.CreatedAtUtc);

            return details;
        }
        catch (BotCommandException)
        {
            return TicketDetails.ParseFields(duration: null, reason);
        }
    }

    private static async Task UpdateActiveRestrictionsAsync(
        IQueryable<Ticket> matching,
        ModerationAuditChange observation,
        IReadOnlyDictionary<Guid, ulong> operationAudits,
        Func<ulong, Task<bool>> resolveReviewPermissionAsync,
        CancellationToken ct)
    {
        List<Ticket> active = await matching
            .Where(ticket => ticket.Status == TicketStatus.Active
                             && ticket.CreatedAtUtc <= observation.CreatedAtUtc
                             && (ticket.LastAuditId == null || ticket.LastAuditId < observation.AuditId))
            .ToListAsync(ct);

        foreach (Ticket ticket in active)
        {
            if (observation.OperationId.TryGet(out Guid operationId) && ticket.Pending?.Id == operationId)
            {
                if (!observation.ShowsRequestedChange(ticket.Pending))
                    continue;

                if (ticket.Pending.Kind == TicketOperationKind.SetTimeoutExpiry)
                {
                    if (ticket.ExpirySuspended && ticket.Pending.RequestedBy is null)
                        continue;

                    var canReview = ticket.Pending.RequestedBy is { } requester && await resolveReviewPermissionAsync(requester);
                    ticket.ConfirmTimeoutChange(observation.CreatedAtUtc, canReview);
                }
                else
                {
                    ticket.End(ticket.ExpiresAtUtc <= observation.CreatedAtUtc ? TicketStatus.Expired : TicketStatus.Reverted);
                    ticket.Pending = null;
                }
            }
            else if (observation.Removed)
            {
                ticket.End(TicketStatus.Reverted);
                ticket.Pending = null;
            }
            else if (!observation.OperationId.HasValue
                     && observation.PreviousTimeout > observation.CreatedAtUtc
                     && observation.Timeout.TryGet(out DateTimeOffset until))
            {
                var seconds = Math.Max(1, (long)Math.Ceiling((until - ticket.CreatedAtUtc).TotalSeconds));
                ulong? moderator = observation.ModeratorIsBot ? null : observation.ModeratorUserId;
                var canReview = moderator.HasValue && !observation.RequiresApproval && await resolveReviewPermissionAsync(moderator.Value);
                ticket.SetDuration(seconds, moderator, until, canReview, observation.RequiresApproval);
                ticket.ObserveTimeoutWindow(until, observation.CreatedAtUtc);

                if (ticket.Pending is { } pending
                    && !(operationAudits.TryGetValue(pending.Id, out var audit) && audit > observation.AuditId))
                    ticket.Pending = null;
            }
            else
                continue;

            ticket.LastAuditId = observation.AuditId;
            ticket.AdvanceVersion();
        }
    }

    private async Task RecordAuditAsync(
        BotDbContext db,
        TicketConfiguration config,
        ModerationAuditChange observation,
        IReadOnlyDictionary<Guid, ulong> operationAudits,
        bool automodEnabled,
        Func<ulong, Task<bool>> resolveReviewPermissionAsync,
        CancellationToken ct)
    {
        if (observation.RestoredTicketNumber is { } restoredNumber)
        {
            await db.Tickets
                .Where(ticket => ticket.GuildId == observation.GuildId
                                 && ticket.Number == restoredNumber
                                 && ticket.Action == TicketAction.Role
                                 && ticket.RoleId == observation.RoleId
                                 && ticket.SubjectUserId == observation.SubjectUserId
                                 && ticket.LastAuditId < observation.AuditId)
                .ExecuteUpdateAsync(update => update.SetProperty(ticket => ticket.LastAuditId, observation.AuditId), ct);

            return;
        }

        IQueryable<Ticket> matching = db.Tickets
            .Where(ticket => ticket.GuildId == observation.GuildId
                             && ticket.SubjectUserId == observation.SubjectUserId
                             && ticket.Action == observation.Action
                             && ticket.RoleId == observation.RoleId);

        var capture = config.Enabled && automodEnabled && config.CaptureFromUtc <= observation.CreatedAtUtc;

        var tracked = observation.Action != TicketAction.Role
                      || (observation.RoleId is { } role && config.TrackedRoleIds.Contains(checked((long)role)));

        if (capture
            && tracked
            && observation.CreatesTicket
            && !observation.OperationId.HasValue
            && !await matching.AnyAsync(ticket => ticket.SourceAuditId == observation.AuditId, ct))
        {
            await CreateAuditTicketAsync(db, observation, resolveReviewPermissionAsync);
        }

        if (observation.Removed || observation.Action == TicketAction.Timeout)
            await UpdateActiveRestrictionsAsync(matching, observation, operationAudits, resolveReviewPermissionAsync, ct);

        if (await db.SaveChangesAsync(ct) > 0)
            reviewSummary.MarkDirty(observation.GuildId);
    }
}