using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Discord.Net;
using SylvanBot.Application.Features.Crabs;
using SylvanBot.Gateway;

namespace SylvanBot.Features.Crabs;

public sealed class CrabPublisher(
    DiscordSocketClient client,
    CrabGame game,
    CrabRecords records,
    CrabIcons icons,
    TimeProvider clock,
    ILogger logger) : BackgroundService, IDiscordGatewayHandler
{
    private readonly ILogger _log = logger.ForContext<CrabPublisher>();
    private readonly ConcurrentDictionary<ulong, ulong> _watched = new ConcurrentDictionary<ulong, ulong>();
    private readonly Dictionary<ulong, Retry> _retries = [];
    private readonly HashSet<ulong> _deferredCleanup = [];
    private readonly Dictionary<ulong, (ulong? Channel, string Reason)> _faults = [];
    private DateTimeOffset _sweep;
    private int _artwork;
    private int _ready;

    public Task InitializeAsync(CancellationToken ct)
    {
        client.Ready += ReadyAsync;
        client.GuildAvailable += AvailableAsync;
        client.MessageDeleted += DeletedAsync;
        client.MessagesBulkDeleted += BulkDeletedAsync;
        return Task.CompletedTask;
    }

    public void Unsubscribe()
    {
        client.Ready -= ReadyAsync;
        client.GuildAvailable -= AvailableAsync;
        client.MessageDeleted -= DeletedAsync;
        client.MessagesBulkDeleted -= BulkDeletedAsync;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(3), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _log.Warning("Crab publication discovery failed ({FailureType})", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken);
            }
        }
    }

    private Task ReadyAsync()
    {
        Interlocked.Exchange(ref _ready, 1);
        return Task.CompletedTask;
    }

    private Task AvailableAsync(SocketGuild guild)
    {
        game.Refresh(guild.Id);
        return Task.CompletedTask;
    }

    private Task DeletedAsync(Cacheable<IMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel)
    {
        if (_watched.TryGetValue(message.Id, out var guild))
            game.Refresh(guild);
        return Task.CompletedTask;
    }

    private Task BulkDeletedAsync(IReadOnlyCollection<Cacheable<IMessage, ulong>> messages, Cacheable<IMessageChannel, ulong> channel)
    {
        foreach (var message in messages)
            if (_watched.TryGetValue(message.Id, out var guild))
                game.Refresh(guild);
        return Task.CompletedTask;
    }

    private async Task TickAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        var artwork = icons.Revision;
        var sweep = Interlocked.Exchange(ref _ready, 0) != 0 || artwork != _artwork || now >= _sweep;
        ulong[] commissioned = sweep ? await records.CommissionedAsync(ct) : [];
        if (sweep)
        {
            _deferredCleanup.Clear();
            _artwork = artwork;
            _sweep = NextSweep(now);
        }

        var guilds = CollectWork(now, sweep, commissioned);
        foreach (var guild in guilds)
        {
            ct.ThrowIfCancellationRequested();
            await RefreshAsync(guild, ct);
        }
    }

    private IEnumerable<ulong> CollectWork(DateTimeOffset now, bool sweep, ulong[] commissioned)
    {
        var changes = game.TakeChanges();
        HashSet<ulong> guilds = [.. changes.Keys, .. commissioned];
        foreach ((var guild, Retry retry) in _retries)
            if (retry.At <= now)
                guilds.Add(guild);

        foreach (var guild in guilds)
        {
            var configured = changes.TryGetValue(guild, out var changed) && changed;
            if (configured)
                _retries.Remove(guild);
            if (!sweep && _retries.TryGetValue(guild, out Retry? retry) && retry.At > now)
                continue;

            yield return guild;
        }
    }

    // The quarter-hour boundary always includes midnight and noon, even on an idle server.
    internal static DateTimeOffset NextSweep(DateTimeOffset now) =>
        DateTimeOffset.FromUnixTimeSeconds(((now.ToUnixTimeSeconds() / 900) + 1) * 900);

    private async Task RefreshAsync(ulong guild, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        ILogger log = _log
            .ForContext("GuildId", guild)
            .ForContext("event_kind", "crab.refresh");
        ulong? destination = null;
        try
        {
            var snapshot = await records.SettingsAsync(guild, ct);
            if (!snapshot.TryGet(out CrabSettings? settings))
            {
                _retries.Remove(guild);
                return;
            }

            DateOnly nextDay = settings.ClosedThrough?.AddDays(1) ?? GazetteIssue.Day(settings.CommissionedAtUtc!.Value);
            if (nextDay < GazetteIssue.Day(clock.GetUtcNow()))
                settings = await CloseAsync(settings, log, ct);

            destination = settings.BoardChannelId;
            Watch(settings);
            if (!CanPublish(settings, log))
            {
                _retries.Remove(guild);
                return;
            }

            if (_retries.ContainsKey(guild))
                log.Information("Retrying crab publication in {ChannelId}", destination);

            CrabPublicationRun run = new CrabPublicationRun(client, game, records, icons, clock, log, settings, ct);
            try
            {
                await run.PublishAsync(_deferredCleanup);
            }
            finally
            {
                log = run.Diagnostics;
                Watch(settings);
            }

            _retries.Remove(guild);
            _faults.Remove(guild);
            log.Debug("Crab refresh {Outcome} in {ElapsedMs} ms", "verified", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            RetryLater(guild, destination, log, started, ex);
        }
    }

    private async Task<CrabSettings> CloseAsync(CrabSettings settings, ILogger log, CancellationToken ct)
    {
        while (await game.CloseDayAsync(settings.GuildId, ct))
        {
            settings = (await records.SettingsAsync(settings.GuildId, ct)).Value;
            log.Information("Closed crab proceedings for {Day}", settings.ClosedThrough);
        }

        return settings;
    }

    private void Watch(CrabSettings settings)
    {
        CrabPublication state = CrabPublication.Read(settings.Publication);
        foreach ((var id, var guild) in _watched)
            if (guild == settings.GuildId && !Array.Exists(state.Active, post => post.Id == id))
                _watched.TryRemove(id, out _);

        foreach (CrabPublication.Post post in state.Active)
            _watched[post.Id] = settings.GuildId;
    }

    private bool CanPublish(CrabSettings settings, ILogger log)
    {
        var guild = settings.GuildId;
        if (settings.BoardChannelId is not { } channel || channel == settings.GameplayChannel)
        {
            Fault(guild, settings.BoardChannelId, "No separate board channel", log);
            return false;
        }

        if (client.ConnectionState != ConnectionState.Connected || client.GetGuild(guild) is not { IsConnected: true } server)
            return false;

        SocketTextChannel? board = server.GetTextChannel(channel);
        if (board is null || server.CurrentUser.GetPermissions(board) is not
            { ViewChannel: true, ReadMessageHistory: true, SendMessages: true, AttachFiles: true })
        {
            Fault(guild, channel, "Missing board channel or permissions", log);
            return false;
        }

        return true;
    }

    private void RetryLater(ulong guild, ulong? channel, ILogger log, long started, Exception ex)
    {
        var attempts = _retries.TryGetValue(guild, out Retry? retry) ? Math.Min(6, retry.Attempts + 1) : 1;
        var seconds = Math.Min(300, 5 << attempts);
        _retries[guild] = new Retry(clock.GetUtcNow().AddSeconds(seconds), attempts);
        if (ex is UnauthorizedAccessException or HttpException { HttpCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
        {
            Fault(guild, channel, ex.GetType().Name, log);
            return;
        }

        log.Warning("Crab refresh {Outcome} in {ElapsedMs} ms ({FailureType}), retry in {RetrySeconds}s",
            "pending", Stopwatch.GetElapsedTime(started).TotalMilliseconds, ex.GetType().Name, seconds);
    }

    private void Fault(ulong guild, ulong? channel, string reason, ILogger log)
    {
        if (_faults.TryGetValue(guild, out var previous) && previous == (channel, reason))
            return;

        _faults[guild] = (channel, reason);
        log.Warning("Crab publication unavailable for channel {ChannelId} ({Reason})", channel, reason);
    }

    private sealed record Retry(DateTimeOffset At, int Attempts);
}
