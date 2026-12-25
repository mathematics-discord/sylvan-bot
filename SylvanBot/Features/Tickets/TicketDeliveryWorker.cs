using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Gateway;

namespace SylvanBot.Features.Tickets;

[UsedImplicitly]
public sealed class TicketDeliveryWorker(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contextFactory,
    IServiceScopeFactory scopes,
    TicketReviewSummary reviewSummary,
    IHostApplicationLifetime lifetime,
    ILogger logger) : BackgroundService, IDiscordGatewayHandler
{
    private readonly SemaphoreSlim _publications = new SemaphoreSlim(initialCount: 0, maxCount: 1);
    private readonly SemaphoreSlim _prompts = new SemaphoreSlim(initialCount: 0, maxCount: 1);
    private readonly ILogger _logger = logger.ForContext<TicketDeliveryWorker>();
    private readonly CancellationToken _stoppingToken = lifetime.ApplicationStopping;
    private bool _ready;

    public Task InitializeAsync(CancellationToken ct)
    {
        client.Ready += OnReadyAsync;
        client.MessageReceived += OnMessageAsync;
        return Task.CompletedTask;
    }

    public void Unsubscribe()
    {
        client.Ready -= OnReadyAsync;
        client.MessageReceived -= OnMessageAsync;
    }

    public void Wake(ulong guildId = 0)
    {
        if (guildId != 0)
            reviewSummary.MarkDirty(guildId);

        Signal(_publications);
        Signal(_prompts);
    }

    public override async Task StopAsync(CancellationToken token)
    {
        Unsubscribe();
        await base.StopAsync(token);
    }

    public override void Dispose()
    {
        _publications.Dispose();
        _prompts.Dispose();
        base.Dispose();
    }

    protected override Task ExecuteAsync(CancellationToken token) => Task.WhenAll(
        RunAsync(_publications, PublishAsync, token),
        RunAsync(_prompts, ProcessModeratorsAsync, token));

    private static void Signal(SemaphoreSlim semaphore)
    {
        try
        {
            semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // Durable work is already scheduled.
        }
    }

    private async Task OnMessageAsync(SocketMessage message)
    {
        if (message is not { Channel: IDMChannel channel, Source: MessageSource.User }
            || message.Type is not (MessageType.Default or MessageType.Reply)
            || message.Reference?.ReferenceType is { IsSpecified: true, Value: MessageReferenceType.Forward }
            || string.IsNullOrWhiteSpace(message.Content))
            return;

        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            TicketReminders reminders = scope.ServiceProvider.GetRequiredService<TicketReminders>();
            string response;

            try
            {
                DotNext.Optional<(ulong GuildId, string Response)> result = await reminders.ReplyAsync(message, _stoppingToken);

                if (!result.HasValue)
                    return;

                response = result.Value.Response;
                Wake(result.Value.GuildId);
            }
            catch (BotCommandException exception)
            {
                response = exception.Message;
            }

            await channel.SendMessageAsync(response, allowedMentions: AllowedMentions.None, options: TicketBoundary.Options(_stoppingToken));
        }
        catch (Exception exception) when (!_stoppingToken.IsCancellationRequested)
        {
            _logger.Warning("Ticket DM handling failed for message {MessageId} ({FailureType})", message.Id, exception.GetType().Name);
        }
    }

    private async Task RunAsync(SemaphoreSlim wake, Func<CancellationToken, Task> process, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await wake.WaitAsync(TimeSpan.FromSeconds(30), token);

                if (!_ready || client.ConnectionState != ConnectionState.Connected)
                    continue;

                try
                {
                    await process(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _logger.Warning("Ticket delivery pass failed ({FailureType})", exception.GetType().Name);
                }

                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _logger.Debug("Ticket delivery loop stopped");
        }
    }

    private Task OnReadyAsync()
    {
        _ready = true;
        Wake();
        return Task.CompletedTask;
    }

    private async Task PublishAsync(CancellationToken token)
    {
        long after = 0;

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        TicketPublisher publisher = scope.ServiceProvider.GetRequiredService<TicketPublisher>();

        while (true)
        {
            List<(ulong GuildId, long Id)> batch;

            await using (BotDbContext db = await contextFactory.CreateDbContextAsync(token))
            {
                IQueryable<(ulong GuildId, long Id)> pending =
                    from ticket in db.Tickets
                    where ticket.Id > after
                    let publicationAllowed = db.TicketConfigurations.Any(config =>
                        config.GuildId == ticket.GuildId
                        && (ticket.Hidden || (config.Enabled && config.DestinationChannelId != null)))
                    let needsPublication =
                        !ticket.Hidden
                        && !ticket.SendUncertain
                        && !ticket.Publications.Any(reference => reference.Current && !reference.Removed)
                    let needsSynchronisation = ticket.Publications.Any(reference =>
                        !reference.Removed
                        && (reference.ApprovalReactionCleanupPending
                            || ticket.Hidden
                            || !reference.Current
                            || reference.Revision != ticket.Version))
                    where publicationAllowed && (needsPublication || needsSynchronisation)
                    orderby ticket.Id
                    select new ValueTuple<ulong, long>(ticket.GuildId, ticket.Id);

                batch = await pending
                    .Take(100)
                    .ToListAsync(token);
            }

            if (batch.Count == 0)
                break;

            foreach ((ulong guildId, long id) in batch)
                if (await publisher.SynchronizeAsync(guildId, id, token))
                    reviewSummary.MarkDirty(guildId);

            after = batch[^1].Id;
        }

        await reviewSummary.RefreshAsync(token);
    }

    private async Task ProcessModeratorsAsync(CancellationToken token)
    {
        ulong after = 0;

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        TicketReminders reminders = scope.ServiceProvider.GetRequiredService<TicketReminders>();

        while (true)
        {
            await using BotDbContext db = await contextFactory.CreateDbContextAsync(token);

            IQueryable<ulong> enabled = db.TicketConfigurations
                .Where(config => config.Enabled && config.DestinationChannelId != null)
                .Select(config => config.GuildId);

            IQueryable<ulong> moderators = db.TicketModerators
                .Where(moderator => moderator.ActiveTicketId != null)
                .Select(moderator => moderator.UserId);

            List<ulong> users = await db.Tickets
                .Where(ticket => !ticket.Hidden
                    && !ticket.ReminderExempt
                    && (ticket.InitialPromptAfterUtc != null || string.IsNullOrWhiteSpace(ticket.Comment))
                    && enabled.Contains(ticket.GuildId))
                .Select(ticket => ticket.ModeratorUserId)
                .Union(moderators)
                .Where(user => user > after)
                .OrderBy(user => user)
                .Take(100)
                .ToListAsync(token);

            if (users.Count == 0)
                return;

            foreach (ulong user in users)
                try
                {
                    await reminders.RemindAsync(user, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _logger.Warning("Ticket reminder failed for moderator {ModeratorId} ({FailureType})", user, exception.GetType().Name);
                }

            after = users[^1];
        }
    }
}