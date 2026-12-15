using SylvanBot.Application.Features.MessageCache;

namespace SylvanBot.Features.MessageCache;

public sealed class MessageCacheMaintenanceWorker(MessageSnapshotCache cache, ILogger logger) : BackgroundService
{
    private readonly ILogger _logger = logger.ForContext<MessageCacheMaintenanceWorker>();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromMinutes(1));

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!cache.Ready)
                    continue;

                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));

                try
                {
                    await cache.PruneAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _logger.Warning("Message-cache maintenance failed: {ExceptionType}", propertyValue: exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}