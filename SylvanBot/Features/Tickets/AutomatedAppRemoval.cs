using SylvanBot.Application.Features.Tickets;

namespace SylvanBot.Features.Tickets;

// This integration removes its own app using a kick. Only this exact pair is exempt.
internal static class AutomatedAppRemoval
{
    private const ulong Mathematics = 268882317391429632;
    private const ulong ServiceAccount = 1537914523141406832;
    private const ulong AppAccount = 1587025441649336381;

    public static bool Matches(ulong guildId, ulong moderatorId, ulong subjectId) =>
        guildId == Mathematics && moderatorId == ServiceAccount && subjectId == AppAccount;

    // Keep tickets captured before the fix in history without attributing an approval.
    public static IQueryable<Ticket> ExcludeRemovals(IQueryable<Ticket> tickets) =>
        tickets.Where(ticket => !(ticket.GuildId == Mathematics
            && ticket.Action == TicketAction.Kick
            && ticket.ModeratorUserId == ServiceAccount
            && ticket.SubjectUserId == AppAccount
            && ticket.SourceAuditId != null));
}