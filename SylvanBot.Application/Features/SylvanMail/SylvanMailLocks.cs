using System.Collections.Concurrent;

namespace SylvanBot.Application.Features.SylvanMail;

// One SylvanMail process owns this mailbox. Gateway events, commands and maintenance share these gates.
public sealed class SylvanMailLocks
{
    private readonly ConcurrentDictionary<ulong, SemaphoreSlim> _conversations = new ConcurrentDictionary<ulong, SemaphoreSlim>();
    private readonly SemaphoreSlim _settings = new SemaphoreSlim(1, 1);

    public Task<IDisposable> ConversationAsync(ulong userId, CancellationToken ct) =>
        AcquireAsync(_conversations.GetOrAdd(userId, static _ => new SemaphoreSlim(1, 1)), ct);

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