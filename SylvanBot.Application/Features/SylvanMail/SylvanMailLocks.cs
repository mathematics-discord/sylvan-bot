namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailLocks
{
    private readonly SemaphoreSlim _mailbox = new SemaphoreSlim(initialCount: 1, maxCount: 1);
    private readonly SemaphoreSlim _settings = new SemaphoreSlim(initialCount: 1, maxCount: 1);

    public Task<IDisposable> MailboxAsync(CancellationToken ct) => AcquireAsync(_mailbox, ct);

    internal Task<IDisposable> SettingsAsync(CancellationToken ct) => AcquireAsync(_settings, ct);

    private static async Task<IDisposable> AcquireAsync(SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}