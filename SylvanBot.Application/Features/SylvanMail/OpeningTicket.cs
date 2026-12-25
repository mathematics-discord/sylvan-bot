using SylvanBot.Application.Features.Tickets;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed record OpeningTicket(long Number, bool Hidden, TicketAction Action, ulong ModeratorId, Optional<TicketMessage> Message);