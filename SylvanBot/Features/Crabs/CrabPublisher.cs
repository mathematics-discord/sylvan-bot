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
/// <param name="game">Reserves reporting intervals and saves durable publication progress.</param>
/// <param name="records">Reads current boards and retained proceedings.</param>
/// <param name="icons">Provides consistent artwork for each refresh.</param>
/// <param name="clock">Schedules the 08:00 and 20:00 UTC presses and retries.</param>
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

    private bool ProductionReady => _orderReady && OrderSignal.Production && client.CurrentUser.Id == Proclamation.Sylvan;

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

    // The quarter-hour boundary always includes 08:00 and 20:00 UTC, even on an idle server.
    internal static DateTimeOffset NextSweep(DateTimeOffset now) =>
        DateTimeOffset.FromUnixTimeSeconds(((now.ToUnixTimeSeconds() / 900) + 1) * 900);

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
        if (_watched.TryGetValue(message.Id, out ulong guild))
            game.Refresh(guild);

        return Task.CompletedTask;
    }

    private Task BulkDeletedAsync(IReadOnlyCollection<Cacheable<IMessage, ulong>> messages, Cacheable<IMessageChannel, ulong> channel)
    {
        foreach (Cacheable<IMessage, ulong> message in messages)
            if (_watched.TryGetValue(message.Id, out ulong guild))
                game.Refresh(guild);

        return Task.CompletedTask;
    }

    private async Task TickAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        RetryCirculation(now);

        if (_orderReady && File.Exists(OrderSignal.Path))
            game.Refresh(Proclamation.Guild, RefreshScope.Configuration);

        int artwork = icons.Revision;
        bool sweep = SweepDue(now, artwork);
        ulong[] commissioned = sweep ? await records.CommissionedAsync(ct) : [];

        if (sweep)
        {
            _deferredCleanup.Clear();

            foreach (ulong guild in commissioned)
                _checkHolders[guild] = true;

            _artwork = artwork;
            _sweep = NextSweep(now);
        }

        IEnumerable<(ulong Guild, bool ScoresOnly)> guilds = CollectWork(now, sweep, commissioned);

        foreach ((ulong guild, bool scoresOnly) in guilds)
        {
            ct.ThrowIfCancellationRequested();
            await RefreshAsync(guild, scoresOnly, ct);
        }
    }

    private bool SweepDue(DateTimeOffset now, int artwork)
    {
        bool ready = Interlocked.Exchange(ref _ready, value: 0) != 0;

        if (ready || _warmingUntil == default)
            _warmingUntil = now.AddMinutes(1);

        return ready || artwork != _artwork || now >= _sweep;
    }

    private IEnumerable<(ulong Guild, bool ScoresOnly)> CollectWork(DateTimeOffset now, bool sweep, ulong[] commissioned)
    {
        IReadOnlyDictionary<ulong, RefreshScope> changes = game.TakeChanges();
        HashSet<ulong> guilds = [.. changes.Keys, .. commissioned];

        foreach ((ulong guild, Retry retry) in _retries)
            if (retry.At <= now)
                guilds.Add(guild);

        foreach (ulong guild in guilds)
        {
            RefreshScope scope = changes.GetValueOrDefault(guild, RefreshScope.All);

            if (scope == RefreshScope.Configuration)
                _retries.Remove(guild);

            if (!sweep && _retries.TryGetValue(guild, out Retry? retry) && retry.At > now)
                continue;

            bool scoresOnly = scope == RefreshScope.Scores && !sweep && !_retries.ContainsKey(guild);
            yield return (guild, scoresOnly);
        }
    }

    private async Task RefreshAsync(ulong guild, bool scoresOnly, CancellationToken ct)
    {
        long started = Stopwatch.GetTimestamp();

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

            destination = settings.BoardChannelId;
            Watch(settings);

            if (client.ConnectionState != ConnectionState.Connected || client.GetGuild(guild) is not { IsConnected: true } server)
            {
                _retries.Remove(guild);
                return;
            }

            if (scoresOnly)
            {
                CrabPublication state = CrabPublication.Read(settings.Publication);
                scoresOnly = state.Sending is null && !state.Next(settings, clock.GetUtcNow()).HasValue;
            }

            bool circulationReady = await CirculationAsync(server, settings, scoresOnly, log, ct);

            if (!BoardConfigured(settings, log))
                return;

            if (_retries.ContainsKey(guild))
                log.Debug("Retrying crab publication in {ChannelId}", destination);

            CrabPublicationRun run = new CrabPublicationRun(client, game, records, icons, clock, log, settings, ct)
            {
                WarmingUp = clock.GetUtcNow() < _warmingUntil, PressReady = ProductionReady,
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

            string outcome = run.Deferred ? "deferred" : "verified";
            log.Debug("Crab refresh {Outcome} in {ElapsedMs} ms", outcome, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            RetryLater(guild, destination, log, started, ex);
        }
    }

    private void Watch(CrabSettings settings)
    {
        if (settings.GazetteRoleId is { } role)
            _roles[settings.GuildId] = role;

        CrabPublication state = CrabPublication.Read(settings.Publication);

        HashSet<ulong> watched = state.Active
            .Concat(state.InPrint)
            .Select(post => post.Id)
            .ToHashSet();

        foreach ((ulong id, ulong guild) in _watched)
            if (guild == settings.GuildId && !watched.Contains(id))
                _watched.TryRemove(id, out _);

        foreach (ulong id in watched)
            _watched[id] = settings.GuildId;
    }

    private bool BoardConfigured(CrabSettings settings, ILogger log)
    {
        ulong guild = settings.GuildId;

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
        int attempts = _retries.TryGetValue(guild, out Retry? retry) ? Math.Min(val1: 6, retry.Attempts + 1) : 1;
        int seconds = Math.Min(val1: 300, 5 << attempts);
        _retries[guild] = new Retry(clock.GetUtcNow().AddSeconds(seconds), attempts);

        if (ex is CrabPublicationRun.Blocked blocked)
        {
            Fault(guild, blocked.Channel, blocked.Message, log);
            return;
        }

        if (ex is InvalidDataException)
        {
            Fault(guild, channel, ex.Message, log);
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