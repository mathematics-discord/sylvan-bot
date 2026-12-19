using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Gateway;

namespace SylvanBot.Features.SylvanMail;

public sealed class SylvanMailMaintenance(
    DiscordSocketClient client,
    SylvanMailClient mail,
    SylvanMailSilences silences,
    SylvanMailConfiguration configuration,
    SylvanMailLifecycle lifecycle,
    ILogger logger) : BackgroundService, IDiscordGatewayHandler
{
    private readonly SemaphoreSlim _restoreRequested = new SemaphoreSlim(0);
    private readonly TaskCompletionSource _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task InitializeAsync(CancellationToken ct)
    {
        client.Ready += ReadyAsync;
        configuration.DestinationChanged += DestinationChanged;

        return Task.CompletedTask;
    }

    public void Unsubscribe()
    {
        client.Ready -= ReadyAsync;
        configuration.DestinationChanged -= DestinationChanged;
    }

    public override void Dispose()
    {
        _restoreRequested.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _ready.Task.WaitAsync(stoppingToken);
        // Bulk forum updates must not delay the minute-by-minute closure check.
        await Task.WhenAll(MaintainAsync(stoppingToken), CheckDeadlinesAsync(stoppingToken));
    }

    private Task ReadyAsync()
    {
        _restoreRequested.Release();
        _ready.TrySetResult();
        return Task.CompletedTask;
    }

    private void DestinationChanged(object? sender, EventArgs args) => _restoreRequested.Release();

    private async Task CheckDeadlinesAsync(CancellationToken ct)
    {
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromMinutes(1));

        do
        {
            if (client.ConnectionState != ConnectionState.Connected)
                continue;

            try
            {
                if (mail.IsReady)
                    await silences.ExpireDueAsync(ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.Warning(exception, "ModMail could not check for expired silences");
            }

            try
            {
                await lifecycle.CloseDueAsync(ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.Warning(exception, "ModMail could not check for due closures");
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task MaintainAsync(CancellationToken stoppingToken)
    {
        var restore = false;
        DateTimeOffset checkTagsAt = DateTimeOffset.MinValue;

        while (!stoppingToken.IsCancellationRequested)
        {
            if (await _restoreRequested.WaitAsync(TimeSpan.FromMinutes(1), stoppingToken))
            {
                restore = true;
                checkTagsAt = DateTimeOffset.MinValue;
            }

            if (client.ConnectionState != ConnectionState.Connected)
                continue;

            try
            {
                if (restore && configuration.Current is null)
                    await configuration.LoadAsync(stoppingToken);

                if (configuration.Current is not { } settings)
                {
                    restore = false;
                    continue;
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;

                if (now >= checkTagsAt && await configuration.PrepareTagsAsync(settings, stoppingToken))
                    checkTagsAt = now.AddDays(1);

                if (restore)
                {
                    await lifecycle.RestoreOpenPostsAsync(stoppingToken);
                    restore = false;
                }

                await lifecycle.MaintainAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.Warning(exception, "ModMail maintenance pass failed");
            }
        }
    }
}