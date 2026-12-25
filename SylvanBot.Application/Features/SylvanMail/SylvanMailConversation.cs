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

    public DateTimeOffset? ClosesAt { get; set; }

    public DateTimeOffset? NextRefreshAt { get; set; }

    public bool Closed { get; set; }

    public bool StatusPending { get; set; }

    public bool NeedsUpdate(bool needsReopen) => Status != Unread || Closed || ClosesAt.HasValue || needsReopen;

    public bool ReceiveMail(bool needsReopen = false)
    {
        bool becameUnread = Status != Unread;

        if (NeedsUpdate(needsReopen))
            Reopen(Unread);

        return becameUnread;
    }

    public void Unresolve() => Reopen(Unresolved);

    public bool ReopenIfClosed(DateTimeOffset now)
    {
        if (!Closed && (ClosesAt is null || ClosesAt > now))
            return false;

        Unresolve();
        return true;
    }

    public bool MarkRead()
    {
        if (Status != Unread)
            return false;

        Unresolve();
        return true;
    }

    public void Resolve(DateTimeOffset deadline)
    {
        Status = Resolved;
        StatusPending = true;
        ClosesAt ??= deadline;
    }

    private void Reopen(SylvanMailStatus status)
    {
        Status = status;
        ClosesAt = null;
        Closed = false;
        StatusPending = true;
    }
}