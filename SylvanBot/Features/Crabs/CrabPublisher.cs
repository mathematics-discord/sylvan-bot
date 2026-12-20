using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Discord.Net;
using SylvanBot.Application.Features.Crabs;
using SylvanBot.Gateway;
using static SylvanBot.Application.Features.Crabs.CrabGame;

namespace SylvanBot.Features.Crabs;

/// <summary>Sole Discord writer for the ordered boards and Gazette, including catch-up and repair.</summary>
/// <param name="client">Reads gateway state and accesses Discord posts.</param>
/// <param name="game">Closes days and saves durable publication progress.</param>
/// <param name="records">Reads current boards and retained proceedings.</param>
/// <param name="icons">Provides consistent artwork for each refresh.</param>
/// <param name="clock">Schedules UTC close, noon publication, and retries.</param>
/// <param name="logger">Records delivery and recovery evidence.</param>
public sealed partial class CrabPublisher(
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
    private DateTimeOffset _warmingUntil;
    private CancellationToken _stopping;
    private int _artwork;
    private int _ready;

    /// <summary>Subscribes to readiness and deletion events that schedule board checks.</summary>
    /// <param name="ct">Gateway startup token. Subscription performs no network work.</param>
    public Task InitializeAsync(CancellationToken ct)
    {
        client.Ready += ReadyAsync;
        client.GuildAvailable += AvailableAsync;
        client.GuildMembersDownloaded += AvailableAsync;
        client.RoleDeleted += RoleDeletedAsync;
        client.GuildMemberUpdated += MemberUpdatedAsync;
        client.UserLeft += LeftAsync;
        client.UserJoined += JoinedAsync;
        client.MessageDeleted += DeletedAsync;
        client.MessagesBulkDeleted += BulkDeletedAsync;
        return Task.CompletedTask;
    }

    /// <summary>Detaches the gateway callbacks when the publisher stops.</summary>
    public void Unsubscribe()
    {
        client.Ready -= ReadyAsync;
        client.GuildAvailable -= AvailableAsync;
        client.GuildMembersDownloaded -= AvailableAsync;
        client.RoleDeleted -= RoleDeletedAsync;
        client.GuildMemberUpdated -= MemberUpdatedAsync;
        client.UserLeft -= LeftAsync;
        client.UserJoined -= JoinedAsync;
        client.MessageDeleted -= DeletedAsync;
        client.MessagesBulkDeleted -= BulkDeletedAsync;
    }

    /// <summary>Runs a single publication loop, including UTC sweeps when nobody is playing.</summary>
    /// <param name="stoppingToken">Stops discovery, retries, and outstanding publication work.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(3), clock);

        while (await timer.WaitForNextTickAsync(stoppingToken))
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

    private Task ReadyAsync()
    {
        _orderReady = true;
        _log.Information("Crabs gateway Ready as {BotId}", client.CurrentUser.Id);
        Interlocked.Exchange(ref _ready, value: 1);
        return Task.CompletedTask;
    }

    private Task AvailableAsync(SocketGuild guild)
    {
        _checkHolders[guild.Id] = true;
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
        foreach (Cacheable<IMessage, ulong> message in messages)
            if (_watched.TryGetValue(message.Id, out var guild))
                game.Refresh(guild);

        return Task.CompletedTask;
    }

    private async Task TickAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        RetryCirculation(now);

        if (_orderReady && File.Exists(OrderSignal.Path))
            game.Refresh(Proclamation.Guild, RefreshScope.Configuration);

        var artwork = icons.Revision;
        var sweep = SweepDue(now, artwork);
        var commissioned = sweep ? await records.CommissionedAsync(ct) : [];

        if (sweep)
        {
            _deferredCleanup.Clear();

            foreach (var guild in commissioned)
                _checkHolders[guild] = true;

            _artwork = artwork;
            _sweep = NextSweep(now);
        }

        IEnumerable<(ulong Guild, bool ScoresOnly)> guilds = CollectWork(now, sweep, commissioned);

        foreach (var (guild, scoresOnly) in guilds)
        {
            ct.ThrowIfCancellationRequested();
            await RefreshAsync(guild, scoresOnly, ct);
        }
    }

    private bool SweepDue(DateTimeOffset now, int artwork)
    {
        var ready = Interlocked.Exchange(ref _ready, value: 0) != 0;

        if (ready || _warmingUntil == default)
            _warmingUntil = now.AddMinutes(1);

        return ready || artwork != _artwork || now >= _sweep;
    }

    private IEnumerable<(ulong Guild, bool ScoresOnly)> CollectWork(DateTimeOffset now, bool sweep, ulong[] commissioned)
    {
        IReadOnlyDictionary<ulong, RefreshScope> changes = game.TakeChanges();
        HashSet<ulong> guilds = [.. changes.Keys, .. commissioned];

        foreach ((var guild, Retry retry) in _retries)
            if (retry.At <= now)
                guilds.Add(guild);

        foreach (var guild in guilds)
        {
            RefreshScope scope = changes.GetValueOrDefault(guild, RefreshScope.All);

            if (scope == RefreshScope.Configuration)
                _retries.Remove(guild);

            if (!sweep && _retries.TryGetValue(guild, out Retry? retry) && retry.At > now)
                continue;

            var scoresOnly = scope == RefreshScope.Scores && !sweep && !_retries.ContainsKey(guild);
            yield return (guild, scoresOnly);
        }
    }

    // The quarter-hour boundary always includes midnight and noon, even on an idle server.
    internal static DateTimeOffset NextSweep(DateTimeOffset now) =>
        DateTimeOffset.FromUnixTimeSeconds(((now.ToUnixTimeSeconds() / 900) + 1) * 900);

    private async Task RefreshAsync(ulong guild, bool scoresOnly, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();

        ILogger log = _log
            .ForContext("GuildId", guild)
            .ForContext("event_kind", "crab.refresh");

        ulong? destination = null;

        try
        {
            DotNext.Optional<CrabSettings> snapshot = await records.SettingsAsync(guild, ct);

            if (!snapshot.TryGet(out CrabSettings? settings))
            {
                _retries.Remove(guild);
                return;
            }

            await ProclaimAsync(settings, log, ct);

            settings = await CloseAsync(settings, log, ct);

            destination = settings.BoardChannelId;
            Watch(settings);

            if (client.ConnectionState != ConnectionState.Connected || client.GetGuild(guild) is not { IsConnected: true } server)
            {
                _retries.Remove(guild);
                return;
            }

            var circulationReady = await CirculationAsync(server, settings, scoresOnly, log, ct);

            if (!BoardConfigured(settings, log))
                return;

            if (_retries.ContainsKey(guild))
                log.Debug("Retrying crab publication in {ChannelId}", destination);

            CrabPublicationRun run = new CrabPublicationRun(client, game, records, icons, clock, log, settings, ct)
            {
                WarmingUp = clock.GetUtcNow() < _warmingUntil,
            };

            try
            {
                await run.PublishAsync(_deferredCleanup, scoresOnly, circulationReady);
            }
            finally
            {
                log = run.Diagnostics;
                Watch(settings);
            }

            _retries.Remove(guild);
            _faults.Remove(guild);

            if (run.Searching)
            {
                game.Refresh(guild);
                return;
            }

            var outcome = run.Deferred ? "deferred" : "verified";
            log.Debug("Crab refresh {Outcome} in {ElapsedMs} ms", outcome, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            RetryLater(guild, destination, log, started, ex);
        }
    }

    private async Task<CrabSettings> CloseAsync(CrabSettings settings, ILogger log, CancellationToken ct)
    {
        DateOnly nextDay = settings.ClosedThrough?.AddDays(1) ?? GazetteIssue.Day(settings.CommissionedAtUtc!.Value);

        if (nextDay >= GazetteIssue.Day(clock.GetUtcNow()))
            return settings;

        while (await game.CloseDayAsync(settings.GuildId, ct))
        {
            settings = (await records.SettingsAsync(settings.GuildId, ct)).Value;
            log.Information("Closed crab proceedings for {Day}", settings.ClosedThrough);
        }

        return settings;
    }

    private void Watch(CrabSettings settings)
    {
        if (settings.GazetteRoleId is { } role)
            _roles[settings.GuildId] = role;

        CrabPublication state = CrabPublication.Read(settings.Publication);

        foreach (var (id, guild) in _watched)
            if (guild == settings.GuildId && !Array.Exists(state.Active, post => post.Id == id))
                _watched.TryRemove(id, out _);

        foreach (CrabPublication.Post post in state.Active)
            _watched[post.Id] = settings.GuildId;
    }

    private bool BoardConfigured(CrabSettings settings, ILogger log)
    {
        var guild = settings.GuildId;

        if (settings.BoardChannelId is not { } channel || channel == settings.GameplayChannel)
        {
            Fault(guild, settings.BoardChannelId, "No separate board channel", log);
            _retries.Remove(guild);
            return false;
        }

        return true;
    }

    private void RetryLater(ulong guild, ulong? channel, ILogger log, long started, Exception ex)
    {
        var attempts = _retries.TryGetValue(guild, out Retry? retry) ? Math.Min(val1: 6, retry.Attempts + 1) : 1;
        var seconds = Math.Min(val1: 300, 5 << attempts);
        _retries[guild] = new Retry(clock.GetUtcNow().AddSeconds(seconds), attempts);

        if (ex is CrabPublicationRun.Blocked blocked)
        {
            Fault(guild, blocked.Channel, blocked.Message, log);
            return;
        }

        if (ex is UnauthorizedAccessException or HttpException { HttpCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
        {
            Fault(guild, channel, ex.GetType().Name, log);
            return;
        }

        log.Warning(
            "Crab refresh {Outcome} in {ElapsedMs} ms ({FailureType}), retry in {RetrySeconds}s",
            "pending",
            Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            ex.GetType().Name,
            seconds);
    }

    private void Fault(ulong guild, ulong? channel, string reason, ILogger log)
    {
        if (_faults.TryGetValue(guild, out (ulong? Channel, string Reason) previous) && previous == (channel, reason))
            return;

        _faults[guild] = (channel, reason);
        log.Warning("Crab publication unavailable for channel {ChannelId} ({Reason})", channel, reason);
    }

    private sealed record Retry(DateTimeOffset At, int Attempts);
}
