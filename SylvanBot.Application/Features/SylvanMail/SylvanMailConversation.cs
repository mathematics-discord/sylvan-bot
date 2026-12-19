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

    public void ReceiveMail() => Reopen(SylvanMailStatus.Unread);

    public void Unresolve() => Reopen(SylvanMailStatus.Unresolved);

    public bool ReopenIfClosed(DateTimeOffset now)
    {
        if (!Closed && (ClosesAt is null || ClosesAt > now))
            return false;

        Unresolve();
        return true;
    }

    public bool MarkRead()
    {
        if (Status != SylvanMailStatus.Unread)
            return false;

        Unresolve();
        return true;
    }

    public DateTimeOffset Resolve(DateTimeOffset deadline)
    {
        Status = SylvanMailStatus.Resolved;
        StatusPending = true;
        return ClosesAt ??= deadline;
    }

    private void Reopen(SylvanMailStatus status)
    {
        Status = status;
        ClosesAt = null;
        Closed = false;
        StatusPending = true;
    }
}