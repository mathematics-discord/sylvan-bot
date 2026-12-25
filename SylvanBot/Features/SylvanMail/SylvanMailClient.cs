using Discord.Rest;

namespace SylvanBot.Features.SylvanMail;

// Owns only the member-facing connection. The unkeyed client always belongs to main Sylvan.
public sealed class SylvanMailClient : IDisposable
{
    private readonly DiscordSocketClient _main;
    private readonly SylvanMailOptions _options;
    private readonly ILogger _logger;
    private readonly TaskCompletionSource _mainReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile SocketSelfUser? _mainReadyUser;
    private volatile bool _authenticated;
    private int _disposed;

    public SylvanMailClient(DiscordSocketClient main, IOptions<SylvanMailOptions> options, ILogger logger)
    {
        _main = main;
        _options = options.Value;
        _logger = logger.ForContext<SylvanMailClient>();

        Client = new DiscordSocketClient(
            new DiscordSocketConfig { GatewayIntents = GatewayIntents.DirectMessages, AlwaysDownloadUsers = false, MessageCacheSize = 0 });

        _main.Ready += MainReadyAsync;
        _main.Disconnected += MainDisconnectedAsync;
        Client.Disconnected += MailDisconnectedAsync;
        Client.Log += LogAsync;
    }

    public DiscordSocketClient Client { get; }

    public ulong MainId => _mainReadyUser?.Id ?? _main.CurrentUser.Id;

    public bool IsAuthenticated => _authenticated;

    // RESUMED restores the previous user. A fresh READY replaces it before Ready fires.
    public bool IsMainReady => _main.ConnectionState == ConnectionState.Connected
        && _mainReadyUser is { } readyUser
        && ReferenceEquals(_main.CurrentUser, readyUser);

    public void RequireAuthenticated()
    {
        if (!_authenticated)
            throw new BotCommandException("ModMail is unavailable.");
    }

    public void RequireMainReady()
    {
        if (!IsMainReady)
            throw new BotCommandException("Main Sylvan is unavailable.");
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        TaskCompletionSource<SocketSelfUser> ready = new TaskCompletionSource<SocketSelfUser>(TaskCreationOptions.RunContinuationsAsynchronously);

        Client.Ready += MailReadyAsync;

        try
        {
            await _mainReady.Task.WaitAsync(deadline.Token);
            await Client.LoginAsync(TokenType.Bot, _options.Token).WaitAsync(deadline.Token);
            RestApplication application = await Client.Rest.GetApplicationInfoAsync(new RequestOptions { CancelToken = deadline.Token });

            if (application.Id != _options.BotId || application.Id == MainId)
                throw new InvalidOperationException("Unexpected ModMail bot identity.");

            _logger.Information("ModMail authenticated as bot {MailBotId}; main bot {MainBotId}", application.Id, MainId);
            _authenticated = true;

            await Client.StartAsync().WaitAsync(deadline.Token);
            SocketSelfUser user = await ready.Task.WaitAsync(deadline.Token);

            if (!user.IsBot || user.Id != _options.BotId)
                throw new InvalidOperationException("Unexpected ModMail bot identity.");

            _logger.Information("ModMail relay ready");

            return;
        }
        catch (Exception exception)
        {
            _logger.Error("ModMail startup failed: {ExceptionType}", exception.GetType().Name);
            using CancellationTokenSource cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await StopAsync(cleanup.Token);
        }
        finally
        {
            Client.Ready -= MailReadyAsync;
        }

        // Do not retain a credential-bearing library exception in host diagnostics.
        throw new InvalidOperationException("ModMail startup failed; check configuration, bot identity and connectivity.");

        Task MailReadyAsync()
        {
            ready.TrySetResult(Client.CurrentUser);
            return Task.CompletedTask;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _authenticated = false;

        try
        {
            await Client.StopAsync().WaitAsync(cancellationToken);
            await Client.LogoutAsync().WaitAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            _logger.Warning("ModMail shutdown interrupted: {ExceptionType}", exception.GetType().Name);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, value: 1) != 0)
            return;

        _authenticated = false;
        _main.Ready -= MainReadyAsync;
        _main.Disconnected -= MainDisconnectedAsync;
        Client.Disconnected -= MailDisconnectedAsync;
        Client.Log -= LogAsync;
        Client.Dispose();
    }

    private Task MainReadyAsync()
    {
        _mainReadyUser = _main.CurrentUser;
        _mainReady.TrySetResult();

        return Task.CompletedTask;
    }

    private Task MainDisconnectedAsync(Exception exception)
    {
        _logger.Warning("Main gateway disconnected; ModMail relay paused");

        return Task.CompletedTask;
    }

    private Task MailDisconnectedAsync(Exception exception)
    {
        _logger.Warning("ModMail gateway disconnected");

        return Task.CompletedTask;
    }

    private Task LogAsync(LogMessage message)
    {
        // Never forward raw gateway text or exceptions, including authentication diagnostics.
        if (message.Severity <= LogSeverity.Warning)
            _logger.Warning("ModMail gateway diagnostic: {Severity}, {ExceptionType}", message.Severity, message.Exception?.GetType().Name);

        return Task.CompletedTask;
    }
}