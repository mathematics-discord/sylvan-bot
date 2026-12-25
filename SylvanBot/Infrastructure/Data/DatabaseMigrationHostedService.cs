using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Crabs;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Features.Crabs;

namespace SylvanBot.Infrastructure.Data;

public sealed class DatabaseMigrationHostedService(IServiceScopeFactory scopeFactory, CrabGame game, IConfiguration configuration, ILogger logger)
    : IHostedService
{
    private readonly ILogger _logger = logger.ForContext<DatabaseMigrationHostedService>();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        BotDbContext dbContext = scope.ServiceProvider.GetRequiredService<BotDbContext>();

        List<string> pendingMigrations = (await dbContext.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();

        if (pendingMigrations.Count != 0)
            await ApplySchemaAsync(dbContext, pendingMigrations.Count, cancellationToken);

        // Hosted services start in order. Even after a schema-only restart, no gateway or publisher runs
        // until the per-guild data transactions have committed.
        bool production = OrderSignal.IsProduction(configuration["ASPNETCORE_ENVIRONMENT"], configuration["DOTNET_ENVIRONMENT"]);
        await game.ConvertEstablishmentsAsync(production, cancellationToken);
        _logger.Information("Crabs establishment conversion checked before gateway startup");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task ApplySchemaAsync(BotDbContext dbContext, int count, CancellationToken cancellationToken)
    {
        // Historical ticket backfills can exceed the timeout used for ordinary queries.
        dbContext.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));

        _logger.Information("Applying {PendingMigrationCount} pending database migration(s)", count);
        await dbContext.Database.MigrateAsync(cancellationToken);
        _logger.Information("Database migrations applied successfully");
    }
}