using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.Tickets;

public sealed partial class TicketCoordinator
{
    internal async Task<bool> ApproveReactionAsync(ulong guildId, ulong channelId, ulong messageId, ulong userId, CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);

        Ticket? ticket = await db.Tickets
            .Where(ticket => ticket.GuildId == guildId
                             && !ticket.Hidden
                             && ticket.ApprovedAtUtc == null
                             && ticket.Status != TicketStatus.Reverted
                             && ticket.Publications.Any(reference => reference.ChannelId == channelId
                                                                     && reference.MessageId == messageId
                                                                     && reference.Current
                                                                     && !reference.Removed))
            .SingleOrDefaultAsync(token);

        if (ticket is null)
            return false;

        await EnabledAsync(db, guildId, token);

        TicketActor actor = await boundary.GetActorAsync(guildId, userId, token);

        if (!ticket.TryApproveReaction(actor, channelId, messageId))
            return false;

        await SaveAsync(db, token);
        logger.Information("Ticket {TicketNumber} approved by reaction from {UserId} on message {MessageId}", ticket.Number, userId, messageId);
        return true;
    }
}