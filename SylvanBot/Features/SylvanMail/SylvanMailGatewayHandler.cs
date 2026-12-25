using System.Diagnostics;
using System.Threading.Channels;
using Discord.Rest;
using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Gateway;
using static System.StringComparison;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class SylvanMailGatewayHandler(
    DiscordSocketClient client,
    SylvanMailClient mail,
    SylvanMailWorkflow workflow,
    SylvanMailConfiguration configuration,
    SylvanMailLifecycle lifecycle,
    SylvanMailLocks locks,
    ILogger logger) : BackgroundService, IDiscordGatewayHandler
{
    private const string Anonymous = "\U0001F574";
    private const string Signed = "\U0001F9CD";
    private const string Cancel = "\u274C";
    private static readonly TimeSpan CallbackBudget = TimeSpan.FromSeconds(1);
    private readonly Dictionary<ulong, DraftStatus> _drafts = [];

    // Bounded, transient work only. This is deliberately not a durable queue or a retry worker.
    private readonly Channel<MailWork> _messages = Channel.CreateBounded<MailWork>(
        new BoundedChannelOptions(64) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });

    private readonly SylvanMailInboundIds _inbound = new SylvanMailInboundIds();

    private DateTimeOffset _started;

    private enum DraftStatus
    {
        Pending,
        Consumed,
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        _started = DateTimeOffset.UtcNow;

        try
        {
            await configuration.LoadAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.Warning("ModMail settings could not be loaded at startup: {Error}", error.GetType().Name);
        }

        client.MessageReceived += ReceivedAsync;
        mail.Client.MessageReceived += DmReceivedAsync;
        client.ReactionAdded += ReactionAddedAsync;
    }

    public void Unsubscribe()
    {
        client.MessageReceived -= ReceivedAsync;
        StopMailAdmission();
        client.ReactionAdded -= ReactionAddedAsync;
        _messages.Writer.TryComplete();
    }

    public void StopMailAdmission() => mail.Client.MessageReceived -= DmReceivedAsync;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (MailWork work in _messages.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (work is InboundMail dm && !await WaitForMainAsync(dm, stoppingToken))
                {
                    await workflow.NotifyAsync(dm.Message, SylvanMailWorkflow.Unavailable, stoppingToken);
                    continue;
                }

                using IDisposable mailbox = await locks.MailboxAsync(stoppingToken);
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));

                if (work is InboundMail inbound)
                {
                    if (mail.IsAuthenticated)
                        await workflow.RelayAsync(inbound.Message, timeout.Token, stoppingToken);

                    continue;
                }

                // Only this reader touches drafts. Keep consumed IDs until expiry to reject duplicate creates.
                DateTimeOffset now = DateTimeOffset.UtcNow;

                foreach (ulong id in _drafts.Keys)
                    if (ExpiresAt(id) <= now)
                        _drafts.Remove(id);

                if (work is StaffPost post)
                    await RegisterAsync(post, timeout.Token);
                else if (work is Confirmation confirmation)
                    await ConfirmAsync(confirmation, timeout.Token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                LogFailure(logger, "processing", work.Id, error);
            }
        }
    }

    private static bool IsUserMessage(IUserMessage message) =>
        message is { Author.IsBot: false, Author.IsWebhook: false, Source: MessageSource.User };

    private static DateTimeOffset ExpiresAt(ulong id) => SnowflakeUtils.FromSnowflake(id).AddMinutes(30);

    private static SylvanMailMessage ReadMessage(IUserMessage source)
    {
        ImmutableArray<SylvanMailAttachment> attachments = source
            .Attachments
            .Select(item => new SylvanMailAttachment(item.Url, item.Filename, item.Size, item.IsSpoiler()))
            .ToImmutableArray();

        bool unsupported =
            source.Stickers.Count > 0
            || source.Components.Count > 0
            || source.Poll is not null
            || source.Flags?.HasFlag(MessageFlags.VoiceMessage) == true
            || source.Reference?.ReferenceType is { IsSpecified: true, Value: MessageReferenceType.Forward }
            || (string.IsNullOrWhiteSpace(source.Content) && attachments.IsEmpty && source.Embeds.Count > 0);

        return new SylvanMailMessage(
            source.Id,
            source.Channel.Id,
            source.Author.Id,
            source.Timestamp,
            source.Author.Username,
            source.Content ?? string.Empty,
            attachments,
            unsupported);
    }

    // Consecutive reaction changes share Discord's rate limits. Wait within the caller's
    // cancellation budget. This policy must not be used for sending message payloads.
    private static RequestOptions ReactionOptions(CancellationToken ct) =>
        new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit, UseSystemClock = false };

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
            || source.Channel is not IDMChannel
            || source is not IUserMessage message
            || !IsUserMessage(message)
            || !_inbound.Remember(message.Id))
            return;

        SylvanMailMessage input = ReadMessage(message);

        if (_messages.Writer.TryWrite(new InboundMail(input)))
            return;

        using CancellationTokenSource budget = new CancellationTokenSource(CallbackBudget);
        await workflow.NotifyAsync(input, "ModMail is busy. Your message was not relayed. Please try again later.", budget.Token);
    }

    private async Task ReceivedAsync(SocketMessage source)
    {
        if (source is not IUserMessage message
            || !IsUserMessage(message)
            || source.Channel is not SocketThreadChannel thread
            || !configuration.IsDestination(thread.Guild.Id, thread.ParentChannel.Id))
            return;

        // Snapshot the trigger before queueing. The socket message itself can change while the reader is busy.
        StaffPost post = new StaffPost(
            message,
            thread,
            message.Content ?? string.Empty,
            PingedReplyId(message),
            message.ReferencedMessage?.Author.Id);

        if (_messages.Writer.TryWrite(post))
            return;

        // Discord.NET awaits this handler. Never keep RESUMED behind a full mailbox.
        using CancellationTokenSource budget = new CancellationTokenSource(CallbackBudget);
        using CancellationTokenSource admission = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        admission.CancelAfter(TimeSpan.FromMilliseconds(250));

        try
        {
            await _messages.Writer.WriteAsync(post, admission.Token);
        }
        catch (OperationCanceledException)
        {
            logger.Warning("ModMail staff post {SourceId} was not queued", message.Id);

            try
            {
                using IDisposable mailbox = await locks.MailboxAsync(budget.Token);
                await lifecycle.MarkReadAsync(thread.Guild.Id, thread.ParentChannel.Id, thread.Id, budget.Token);
            }
            catch (Exception error)
            {
                LogFailure(logger, "mark read", thread.Id, error);
            }
        }
        catch (ChannelClosedException)
        {
            // Shutdown.
        }
    }

    private ulong? PingedReplyId(IUserMessage message)
    {
        if (message.Type != MessageType.Reply || message.MentionedUserIds?.Contains(mail.MainId) != true)
            return null;

        return message.Reference?.MessageId is { IsSpecified: true, Value: var id } ? id : message.ReferencedMessage?.Id;
    }

    private async Task<SylvanMailReply?> ParseReplyAsync(
        IMessageChannel channel,
        string content,
        ulong? pingedReplyId,
        ulong? referencedAuthor,
        CancellationToken ct)
    {
        ulong botId = mail.MainId;
        SylvanMailReply? reply = SylvanMailReply.Parse(content, botId, referencedAuthor == botId, pingedReplyId.HasValue);

        if (reply is not null || referencedAuthor.HasValue || pingedReplyId is not { } referenceId)
            return reply;

        IMessage? referenced = await channel.GetMessageAsync(referenceId, CacheMode.AllowDownload, ReactionOptions(ct));
        return referenced?.Author.Id == botId ? new SylvanMailReply(content) : null;
    }

    private async Task RegisterAsync(StaffPost post, CancellationToken ct)
    {
        SocketThreadChannel thread = post.Thread;
        bool mapped = await lifecycle.MarkReadAsync(thread.Guild.Id, thread.ParentChannel.Id, thread.Id, ct);

        if (!mapped)
            return;

        bool live = SnowflakeUtils.FromSnowflake(post.Id) >= _started && DateTimeOffset.UtcNow < ExpiresAt(post.Id);

        if (!live)
            return;

        IUserMessage message = post.Message;
        SylvanMailReply? reply = await ParseReplyAsync(thread, post.Content, post.PingedReplyId, post.ReferencedAuthor, ct);

        if (reply is null)
            return;

        if (!_drafts.TryAdd(post.Id, DraftStatus.Pending))
            return;

        await Task.WhenAll(
            message.AddReactionAsync(new Emoji(Anonymous), ReactionOptions(ct)),
            message.AddReactionAsync(new Emoji(Signed), ReactionOptions(ct)),
            message.AddReactionAsync(new Emoji(Cancel), ReactionOptions(ct)));
    }

    private async Task ReactionAddedAsync(Cacheable<IUserMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel, SocketReaction reaction)
    {
        IChannel? location = channel.HasValue ? channel.Value : client.GetChannel(channel.Id);

        if (reaction.UserId == mail.MainId
            || reaction.Emote is not Emoji emoji
            || location is not SocketThreadChannel thread
            || !configuration.IsDestination(thread.Guild.Id, thread.ParentChannel.Id))
            return;

        string control = emoji.Name.Replace("\uFE0F", string.Empty, Ordinal);

        if (control is not (Anonymous or Signed or Cancel) || ExpiresAt(message.Id) <= DateTimeOffset.UtcNow)
            return;

        Confirmation confirmation = new Confirmation(message.Id, channel.Id, reaction.UserId, control);

        if (_messages.Writer.TryWrite(confirmation))
            return;

        // Overflow cannot inspect or consume reader-owned drafts.
        using CancellationTokenSource budget = new CancellationTokenSource(CallbackBudget);

        try
        {
            if (await VerifyAsync(confirmation, budget.Token) is not null)
                await workflow.ReportStaffAsync(thread.Id, message.Id, "ModMail is busy. This action was not queued.", ct: budget.Token);
        }
        catch (Exception error)
        {
            LogFailure(logger, "confirmation refusal", message.Id, error);
        }
    }

    private async Task<IUserMessage?> VerifyAsync(Confirmation confirmation, CancellationToken ct)
    {
        mail.RequireMainReady();
        IMessageChannel channel = await MessageChannelAsync(client, confirmation.ThreadId, ct, RetryMode.RetryRatelimit);

        if (channel is not RestThreadChannel)
            return null;

        IMessage? source = await channel.GetMessageAsync(confirmation.Id, CacheMode.AllowDownload, ReactionOptions(ct));

        if (source is not IUserMessage message || !IsUserMessage(message) || message.Author.Id != confirmation.ActorId)
            return null;

        bool marked = message.Reactions.TryGetValue(new Emoji(confirmation.Control), out ReactionMetadata reaction) && reaction.IsMe;
        return marked ? message : null;
    }

    private async Task ConfirmAsync(Confirmation confirmation, CancellationToken ct)
    {
        if (!_drafts.TryGetValue(confirmation.Id, out DraftStatus status) || status != DraftStatus.Pending)
            return;

        IUserMessage? source = await VerifyAsync(confirmation, ct);
        DateTimeOffset expiry = ExpiresAt(confirmation.Id);

        if (source?.Channel is not RestThreadChannel thread || expiry <= DateTimeOffset.UtcNow)
            return;

        _drafts[confirmation.Id] = DraftStatus.Consumed;

        if (confirmation.Control is Cancel)
        {
            await source.RemoveAllReactionsAsync(ReactionOptions(ct));
            return;
        }

        SylvanMailDeliveryOutcome outcome = await SendAsync(source, thread, confirmation.Control is Signed, expiry, ct);

        if (outcome.State != SylvanMailDeliveryState.Delivered)
        {
            await workflow.ReportStaffAsync(thread.Id, source.Id, outcome.StaffDetail);
            return;
        }

        using CancellationTokenSource cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        try
        {
            await source.RemoveAllReactionsAsync(ReactionOptions(cleanup.Token));
        }
        catch (Exception error)
        {
            LogFailure(logger, "clear reactions", source.Id, error);
        }

        using CancellationTokenSource marker = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await source.AddReactionAsync(new Emoji("\u2705"), ReactionOptions(marker.Token));
    }

    private async Task<SylvanMailDeliveryOutcome> SendAsync(
        IUserMessage source,
        RestThreadChannel thread,
        bool signed,
        DateTimeOffset expiry,
        CancellationToken ct)
    {
        try
        {
            ulong userId = await workflow.RecipientAsync(thread.GuildId, thread.ParentChannelId, thread.Id, ct);

            SylvanMailReply reply = await ParseReplyAsync(
                    thread,
                    source.Content ?? string.Empty,
                    PingedReplyId(source),
                    source.ReferencedMessage?.Author.Id,
                    ct)
                ?? throw new BotCommandException("Nothing was sent. Mention Sylvan or reply to Sylvan with the ping enabled in a new post.");

            string prefix = signed ? $"From {Format.Sanitize(source.Author.Username)}: " : "From staff: ";
            SylvanMailMessage message = ReadMessage(source) with { Content = reply.Content, OutboundPrefix = prefix };
            return await workflow.SendReplyAsync(message, userId, expiry, ct);
        }
        catch (Exception error)
        {
            LogFailure(logger, "reply", source.Id, error);
            string detail = error is BotCommandException ? error.Message : "Nothing was sent. Check the draft and write a new post.";
            return workflow.Unsent(detail, error);
        }
    }

    private abstract record MailWork(ulong Id);

    private sealed record InboundMail(SylvanMailMessage Message) : MailWork(Message.SourceMessageId)
    {
        public long QueuedAt { get; } = Stopwatch.GetTimestamp();
    }

    private sealed record StaffPost(
        IUserMessage Message,
        SocketThreadChannel Thread,
        string Content,
        ulong? PingedReplyId,
        ulong? ReferencedAuthor) : MailWork(Message.Id);

    private sealed record Confirmation(ulong Id, ulong ThreadId, ulong ActorId, string Control) : MailWork(Id);
}