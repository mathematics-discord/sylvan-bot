namespace SylvanBot.Application.Features.Tickets;

public sealed record TicketActor(
    ulong GuildId,
    ulong UserId,
    bool IsAdministrator,
    bool CanTimeoutMembers,
    bool CanBanMembers = false,
    bool CanKickMembers = false,
    bool CanMuteMembers = false,
    bool CanDeafenMembers = false,
    bool CanManageRoles = false,
    bool CanViewAuditLog = false)
{
    public bool CanApply(TicketAction action) => IsAdministrator
                                                 || action switch
                                                 {
                                                     TicketAction.Note or TicketAction.Timeout => CanTimeoutMembers,
                                                     TicketAction.Ban => CanBanMembers,
                                                     TicketAction.Kick => CanKickMembers,
                                                     TicketAction.Role => CanManageRoles,
                                                     TicketAction.VoiceMute => CanMuteMembers,
                                                     TicketAction.VoiceDeafen => CanDeafenMembers,
                                                     _ => false,
                                                 };
}