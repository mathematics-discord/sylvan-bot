using System.Diagnostics;
using System.Threading.Channels;
using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Gateway;
using static SylvanBot.Features.SylvanMail.MailDelivery;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class MailRuntime(
    DiscordSocketClient client,
    MailClient mail,
    MailConfiguration configuration,
    MemberMail members,
    StaffReplies replies,
    MailDelivery delivery,
    MailForum forum,
    MailCases cases,
    IHostApplicationLifetime lifetime,
    ILogger logger) : BackgroundService, IDiscordGatewayHandler
{
    private static readonly TimeSpan CallbackBudget = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim _mailbox = new SemaphoreSlim(1, 1);

    private readonly Channel<MailWork> _messages = Channel.CreateBounded<MailWork>(
        new BoundedChannelOptions(64) { SingleReader = true });

    private readonly SylvanMailInboundIds _inbound = new SylvanMailInboundIds();
    private bool _retrySettings;

    public async Task InitializeAsync(CancellationToken ct)
    {
        _retrySettings = !await AttemptAsync(logger, lifetime, "load settings", 0, configuration.LoadAsync, ct);
        client.MessageReceived += ReceivedAsync;
        mail.Client.MessageReceived += DmReceivedAsync;
        client.ReactionAdded += ReactionAddedAsync;
    }

    public void Unsubscribe()
    {
        client.MessageReceived -= ReceivedAsync;
        mail.Client.MessageReceived -= DmReceivedAsync;
        client.ReactionAdded -= ReactionAddedAsync;
        _messages.Writer.TryComplete();
    }

    internal async ValueTask<MailboxLease> EnterAsync(CancellationToken ct)
    {
        await _mailbox.WaitAsync(ct);
        return new MailboxLease(_mailbox);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await mail.MainReady.WaitAsync(ct);
        // Bulk forum updates must not delay the minute-by-minute closure check.
        await Task.WhenAll(ReadAsync(ct), MaintainAsync(MailMaintenance.Close, ct), MaintainAsync(MailMaintenance.Refresh, ct));
    }

    private async Task ReadAsync(CancellationToken ct)
    {
        await foreach (MailWork work in _messages.Reader.ReadAllAsync(ct))
        {
            if (work is InboundMail dm && !await WaitForMainAsync(dm, ct))
            {
                await delivery.NotifyAsync(dm.Channel, MemberMail.Unavailable, ct);
                continue;
            }

            using MailboxLease mailbox = await EnterAsync(ct);

            await AttemptAsync(
                logger,
                lifetime,
                "processing",
                work.SourceId,
                token => work switch
                {
                    InboundMail incoming => members.ReceiveAsync(incoming, token),
                    StaffPost post => replies.DiscussAsync(post, token),
                    Confirmation confirmation => replies.ConfirmAsync(confirmation, token),
                    _ => throw new InvalidOperationException(),
                },
                ct,
                seconds: 180);
        }
    }

    private async Task<bool> WaitForMainAsync(InboundMail dm, CancellationToken ct)
    {
        TimeSpan poll = TimeSpan.FromMilliseconds(100);

        while (!mail.IsMainReady)
        {
            TimeSpan remaining = TimeSpan.FromSeconds(30) - Stopwatch.GetElapsedTime(dm.QueuedAt);

            if (remaining <= TimeSpan.Zero)
                return false;

            await Task.Delay(remaining < poll ? remaining : poll, ct);
        }

        return true;
    }

    private async Task DmReceivedAsync(SocketMessage source)
    {
        if (!mail.IsAuthenticated
            || source.Channel is not IDMChannel dm
            || source is not IUserMessage message
            || !IsUserMessage(message)
            || !_inbound.Remember(message.Id))
            return;

        InboundMail input = new InboundMail(
            message.Id,
            dm,
            message.Author.Id,
            message.Timestamp,
            message.Author.Username,
            ReadMessage(message, message.Content ?? string.Empty));

        if (_messages.Writer.TryWrite(input))
            return;

        using CancellationTokenSource budget = new CancellationTokenSource(CallbackBudget);
        await delivery.NotifyAsync(dm, "ModMail is busy. Your message was not relayed. Please try again later.", budget.Token);
    }

    private async Task ReceivedAsync(SocketMessage source)
    {
        if (source is not IUserMessage message
            || !IsUserMessage(message)
            || source.Channel is not SocketThreadChannel thread
            || !configuration.IsDestination(thread.Guild.Id, thread.ParentChannel.Id))
            return;

        StaffPost post = replies.Snapshot(message, thread);

        if (_messages.Writer.TryWrite(post))
            return;

        // Discord.NET awaits this handler. Never keep RESUMED behind a full mailbox.
        using CancellationTokenSource budget = new CancellationTokenSource(CallbackBudget);
        using CancellationTokenSource admission = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        try
        {
            await _messages.Writer.WriteAsync(post, admission.Token);
        }
        catch (OperationCanceledException)
        {
            await AttemptAsync(
                logger,
                lifetime,
                "mark read",
                thread.Id,
                async ct =>
                {
                    logger.Warning("ModMail staff post {SourceId} was not queued", message.Id);
                    using MailboxLease mailbox = await EnterAsync(ct);
                    await replies.DiscussAsync(post, ct, allowDraft: false);
                },
                budget.Token);
        }
        catch (ChannelClosedException)
        {
            // Shutdown.
        }
    }

    private async Task ReactionAddedAsync(Cacheable<IUserMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel, SocketReaction reaction)
    {
        IChannel? location = channel.HasValue ? channel.Value : client.GetChannel(channel.Id);

        if (location is not SocketThreadChannel thread
            || !configuration.IsDestination(thread.Guild.Id, thread.ParentChannel.Id)
            || replies.ReadControl(message.Id, thread, reaction) is not { } confirmation
            || _messages.Writer.TryWrite(confirmation))
            return;

        // Overflow cannot inspect or consume reader-owned drafts.
        await AttemptAsync(
            logger,
            lifetime,
            "confirmation refusal",
            message.Id,
            ct => replies.RefuseAsync(confirmation, ct),
            seconds: 1);
    }

    private async Task MaintainAsync(MailMaintenance work, CancellationToken ct)
    {
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromMinutes(1));

        do
        {
            if (!mail.IsMainReady)
                continue;

            if (work == MailMaintenance.Refresh && _retrySettings)
                _retrySettings = !await AttemptAsync(logger, lifetime, "load settings", 0, configuration.LoadAsync, ct);

            if (!configuration.Current.HasValue)
                continue;

            Guid[] candidates;

            try
            {
                candidates = await cases.CandidatesAsync(work, ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.Warning("ModMail {Work} query failed: {Error}", work, error.GetType().Name);
                continue;
            }

            foreach (Guid id in candidates)
            {
                using MailboxLease mailbox = await EnterAsync(ct);

                if (!mail.IsMainReady)
                    break;

                try
                {
                    await forum.MaintainAsync(work, id, ct);
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    logger.Warning("ModMail maintenance failed for {Id}: {Error}", id, error.GetType().Name);
                }
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}