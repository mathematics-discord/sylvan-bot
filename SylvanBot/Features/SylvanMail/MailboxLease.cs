namespace SylvanBot.Features.SylvanMail;

internal readonly struct MailboxLease(SemaphoreSlim mailbox) : IDisposable
{
    public void Dispose() => mailbox.Release();
}