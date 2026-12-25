namespace SylvanBot.Features.SylvanMail;

internal sealed record Confirmation(ulong Id, SocketThreadChannel Thread, ulong ActorId, Emoji Control) : MailWork(Id);