namespace SylvanBot.Features.SylvanMail;

internal sealed record StaffPost(
    IUserMessage Message,
    SocketThreadChannel Thread,
    string Content,
    ulong? PingedReplyId,
    ulong? ReferencedAuthor) : MailWork(Message.Id);