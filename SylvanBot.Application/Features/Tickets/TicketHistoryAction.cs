namespace SylvanBot.Application.Features.Tickets;

public static class TicketHistoryAction
{
    public const string Historical = nameof(Historical);
    public const string Approved = nameof(Approved);
    public const string SetDuration = nameof(SetDuration);
    public const string SetComment = nameof(SetComment);
    public const string AppendedComment = nameof(AppendedComment);
    public const string Hidden = nameof(Hidden);
    public const string Unhidden = nameof(Unhidden);
    public const string StaffReverted = nameof(StaffReverted);
}