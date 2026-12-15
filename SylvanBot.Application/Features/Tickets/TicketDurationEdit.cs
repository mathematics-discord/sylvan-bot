namespace SylvanBot.Application.Features.Tickets;

public union TicketDurationEdit(TicketDurationEdit.Keep, TicketDurationEdit.Set, TicketDurationEdit.Permanent)
{
    public sealed record Keep;

    public sealed record Set(long Seconds);

    public sealed record Permanent;
}