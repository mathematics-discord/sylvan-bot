using System.Net;
using Discord.Net;
using Discord.Rest;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.Tickets;

public sealed class TicketExpiry(DiscordSocketClient client, TicketBoundary boundary, ILogger logger)
{
    public async Task ReconcileAsync(BotDbContext db, Ticket ticket, DateTimeOffset? lastScan, CancellationToken token)
    {
        if (ticket.SourceAuditId is null)
            ticket.ExpirySuspended = true;

        if (ticket.Status != TicketStatus.Active)
        {
            ticket.Pending = null;

            return;
        }

        if (lastScan is null || ticket.ExpirySuspended || ticket.ExpiresAtUtc is null || ticket.ExpiresAtUtc > DateTimeOffset.UtcNow)
            return;

        if (await HasNewerRestrictionAsync(db, ticket, token))
            return;

        ImmutableArray<ModerationAuditChange> changes = await boundary.ReadAuditAsync(ticket.GuildId, lastScan.Value.AddMinutes(-10), token);

        if (changes.Any(change => change.Action == ticket.Action
                                  && change.SubjectUserId == ticket.SubjectUserId
                                  && change.RoleId == ticket.RoleId
                                  && change.AuditId > ticket.LastAuditId
                                  && !(change.OperationId.TryGet(out Guid operation) && ticket.Pending?.Id == operation)))
            return;

        if (ticket.Action == TicketAction.Ban)
            await RemoveBanAsync(db, ticket, token);
        else
            await RemoveRoleAsync(db, ticket, token);
    }

    internal static Task<bool> HasNewerRestrictionAsync(BotDbContext db, Ticket ticket, CancellationToken token) =>
        db.Tickets.AnyAsync(
            other => other.GuildId == ticket.GuildId
                     && other.SubjectUserId == ticket.SubjectUserId
                     && other.Action == ticket.Action
                     && other.RoleId == ticket.RoleId
                     && other.SourceAuditId > ticket.SourceAuditId,
            token);

    private async Task RemoveRoleAsync(BotDbContext db, Ticket ticket, CancellationToken token)
    {
        if (ticket.Pending is null)
        {
            ticket.Pending = new TicketOperation { Kind = TicketOperationKind.RemoveRole };
            ticket.AdvanceVersion();
        }

        await db.SaveChangesAsync(token);
        RestGuildUser? member = await client.Rest.GetGuildUserAsync(ticket.GuildId, ticket.SubjectUserId, TicketBoundary.Options(token));

        if (member?.RoleIds.Contains(ticket.RoleId!.Value) == true)
        {
            if (ticket.Pending.Attempted && ticket.Pending.RequestedAtUtc > DateTimeOffset.UtcNow.AddSeconds(-30))
                return;

            ticket.Pending.Attempted = true;
            ticket.Pending.RequestedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(token);
            RequestOptions options = TicketBoundary.Options(token);
            options.AuditLogReason = $"Sylvan ticket {ticket.Number}; operation {ticket.Pending.Id:D}";

            try
            {
                await member.RemoveRoleAsync(ticket.RoleId.Value, options);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.Warning("Role expiry pending for ticket {TicketId}: {Failure}", ticket.Id, exception.GetType().Name);

                return;
            }
        }

        await db.PendingRoles
            .Where(value => value.GuildId == ticket.GuildId && value.UserId == ticket.SubjectUserId && value.RoleId == ticket.RoleId)
            .ExecuteDeleteAsync(token);

        ticket.End(TicketStatus.Expired);
        ticket.Pending = null;
    }

    private async Task RemoveBanAsync(BotDbContext db, Ticket ticket, CancellationToken token)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        RestGuild guild = await client.Rest.GetGuildAsync(ticket.GuildId, TicketBoundary.Options(token));
        RestBan? ban = await guild.GetBanAsync(ticket.SubjectUserId, TicketBoundary.Options(token));

        if (ban is not null)
        {
            if (ticket.Pending is { Attempted: true } pending && pending.RequestedAtUtc > now.AddSeconds(-30))
                return;

            ticket.Pending ??= new TicketOperation { Kind = TicketOperationKind.RemoveBan };
            ticket.Pending.RequestedAtUtc = now;
            ticket.Pending.Attempted = true;
            await db.SaveChangesAsync(token);
            RequestOptions options = TicketBoundary.Options(token);
            options.AuditLogReason = $"Sylvan ticket {ticket.Number}; operation {ticket.Pending.Id:D}";

            try
            {
                await guild.RemoveBanAsync(ticket.SubjectUserId, options);
            }
            catch (HttpException exception) when (exception.HttpCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden)
            {
                logger.Warning(exception, "Scheduled unban rejected for ticket {TicketId} in guild {GuildId}", ticket.Id, ticket.GuildId);
                ticket.Pending = null;
                return;
            }
        }

        ticket.End(TicketStatus.Expired);
        ticket.Pending = null;
    }
}