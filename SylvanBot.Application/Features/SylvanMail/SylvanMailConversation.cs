using static SylvanBot.Application.Features.SylvanMail.SylvanMailStatus;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailConversation
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public long Number { get; set; }

    public ulong GuildId { get; set; }

    public ulong ForumId { get; set; }

    public ulong UserId { get; set; }

    public ulong? ThreadId { get; set; }

    public bool Retired { get; set; }

    public bool CreationStarted { get; set; }

    public bool NoticeStarted { get; set; }

    public ulong? NoticeMessageId { get; set; }

    public SylvanMailStatus? Status { get; set; }

    public DateTimeOffset? NextRefreshAt { get; set; }

    public bool StatusPending { get; set; }

    public bool ReceiveMail()
    {
        if (Status != Resolved)
            return false;

        Unresolve();
        return true;
    }

    public void Unresolve()
    {
        Status = Unresolved;
        StatusPending = true;
    }

    public void Resolve()
    {
        Status = Resolved;
        StatusPending = true;
        NextRefreshAt = null;
    }
}