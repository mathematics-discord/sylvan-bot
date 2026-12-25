using Discord.Rest;
using SylvanBot.Application.Features.SylvanMail;
using static SylvanBot.Application.Features.SylvanMail.SylvanMailReply;
using static SylvanBot.Features.SylvanMail.MailDelivery;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class StaffReplies(
    MailClient mail,
    MailCases cases,
    MailForum forum,
    MailDelivery delivery,
    IHostApplicationLifetime lifetime,
    ILogger logger)
{
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly Dictionary<ulong, DraftStatus> _drafts = [];

    internal Confirmation? ReadControl(ulong id, SocketThreadChannel thread, SocketReaction reaction)
    {
        if (reaction.UserId == mail.MainId || reaction.Emote is not Emoji emoji)
            return null;

        string control = emoji.Name.Replace("\uFE0F", string.Empty, StringComparison.Ordinal);

        return control is Anonymous or Signed or Cancel && ExpiresAt(id) > DateTimeOffset.UtcNow
            ? new Confirmation(id, thread, reaction.UserId, new Emoji(control))
            : null;
    }

    internal StaffPost Snapshot(IUserMessage message, SocketThreadChannel thread) =>
        new StaffPost(message, thread, message.Content ?? string.Empty, PingedReplyId(message), message.ReferencedMessage?.Author.Id);

    internal async Task DiscussAsync(StaffPost post, CancellationToken ct, bool allowDraft = true)
    {
        SocketThreadChannel thread = post.Thread;
        MailRead read = await cases.MarkReadAsync(thread.Guild.Id, thread.ParentChannel.Id, thread.Id, ct);

        if (!read.Mapped)
            return;

        try
        {
            if (!allowDraft)
                return;

            IUserMessage source = post.Message;
            DateTimeOffset created = SnowflakeUtils.FromSnowflake(source.Id);

            if (!CanRegister(created, _started, DateTimeOffset.UtcNow) || _drafts.ContainsKey(source.Id))
                return;

            if (!(await ParseReplyAsync(thread, post.Content, post.PingedReplyId, post.ReferencedAuthor, ct)).HasValue)
                return;

            DateTimeOffset now = DateTimeOffset.UtcNow;

            if (Expires(created) <= now)
                return;

            foreach (ulong id in _drafts.Keys)
                if (ExpiresAt(id) <= now)
                    _drafts.Remove(id);

            // A send control without the cancel marker looks like a delivery receipt.
            await source.AddReactionAsync(new Emoji(Cancel), ReactionOptions(ct));
            _drafts.Add(source.Id, DraftStatus.Pending);

            await Task.WhenAll(
                source.AddReactionAsync(new Emoji(Anonymous), ReactionOptions(ct)),
                source.AddReactionAsync(new Emoji(Signed), ReactionOptions(ct)));
        }
        finally
        {
            if (read.Changed.TryGet(out SylvanMailConversation? changed))
                await forum.SyncAsync(changed, ct);
        }
    }

    // Gateway overflow never inspects reader-owned draft state.
    internal async Task RefuseAsync(Confirmation action, CancellationToken ct)
    {
        if (await VerifyAsync(action, ct) is { Channel: RestThreadChannel thread } source
            && source.Reactions.TryGetValue(new Emoji(Cancel), out ReactionMetadata cancel)
            && cancel.IsMe)
            await delivery.ReportAsync(thread, action.Id, "ModMail is busy. This action was not queued.", reply: true, ct);
    }

    internal async Task ConfirmAsync(Confirmation action, CancellationToken ct)
    {
        DateTimeOffset expiry = ExpiresAt(action.Id);

        if (!Pending(_drafts, action.Id, expiry, DateTimeOffset.UtcNow))
            return;

        IUserMessage? source = await VerifyAsync(action, ct);

        if (source?.Channel is not RestThreadChannel thread || !Consume(_drafts, action.Id, expiry, DateTimeOffset.UtcNow))
            return;

        if (action.Control.Name == Cancel)
        {
            await ClearReactionsAsync(source);
            return;
        }

        SylvanMailDeliveryOutcome result = await SendAsync(source, thread, action.Control, expiry, ct);

        if (result.State != SylvanMailDeliveryState.Delivered)
        {
            await delivery.ReportAsync(thread, source.Id, result.StaffDetail, reply: true);
            return;
        }

        await ClearReactionsAsync(source);

        await AttemptAsync(
            logger,
            lifetime,
            "receipt",
            source.Id,
            token => source.AddReactionAsync(action.Control, ReactionOptions(token)),
            seconds: 5);
    }

    private static DateTimeOffset ExpiresAt(ulong id) => Expires(SnowflakeUtils.FromSnowflake(id));

    private ulong? PingedReplyId(IUserMessage message)
    {
        if (message.Type != MessageType.Reply || message.MentionedUserIds?.Contains(mail.MainId) != true)
            return null;

        return message.Reference?.MessageId is { IsSpecified: true, Value: var id } ? id : message.ReferencedMessage?.Id;
    }

    private async Task<DotNext.Optional<string>> ParseReplyAsync(
        IMessageChannel channel,
        string content,
        ulong? pingedReplyId,
        ulong? referencedAuthor,
        CancellationToken ct)
    {
        ulong botId = mail.MainId;
        DotNext.Optional<string> reply = Parse(content, botId, referencedAuthor == botId, pingedReplyId.HasValue);

        if (reply.HasValue || referencedAuthor.HasValue || pingedReplyId is not { } referenceId)
            return reply;

        IMessage? referenced = await channel.GetMessageAsync(referenceId, CacheMode.AllowDownload, ReactionOptions(ct));
        return referenced?.Author.Id == botId ? content : default(DotNext.Optional<string>);
    }

    private async Task<IUserMessage?> VerifyAsync(Confirmation action, CancellationToken ct)
    {
        mail.RequireMainReady();
        SocketThreadChannel origin = action.Thread;
        RestThreadChannel? thread = await forum.FindPostAsync(origin.Guild.Id, origin.ParentChannel.Id, origin.Id, ReactionOptions(ct));

        if (thread is null)
            return null;

        IMessage? source = await thread.GetMessageAsync(action.Id, ReactionOptions(ct));

        if (source is not IUserMessage message || !IsUserMessage(message) || message.Author.Id != action.ActorId)
            return null;

        bool marked = message.Reactions.TryGetValue(action.Control, out ReactionMetadata reaction) && reaction.IsMe;
        return marked ? message : null;
    }

    private Task ClearReactionsAsync(IUserMessage source) =>
        AttemptAsync(
            logger,
            lifetime,
            "clear reactions",
            source.Id,
            token => source.RemoveAllReactionsAsync(ReactionOptions(token)),
            seconds: 5);

    private async Task<SylvanMailDeliveryOutcome> SendAsync(
        IUserMessage source,
        RestThreadChannel thread,
        Emoji control,
        DateTimeOffset expiry,
        CancellationToken ct)
    {
        try
        {
            ulong userId = await cases.RecipientAsync(thread.GuildId, thread.ParentChannelId, thread.Id, ct);

            DotNext.Optional<string> reply = await ParseReplyAsync(
                thread,
                source.Content ?? string.Empty,
                PingedReplyId(source),
                source.ReferencedMessage?.Author.Id,
                ct);

            if (!reply.TryGet(out string? body))
                throw new BotCommandException("Nothing was sent. Mention Sylvan or reply to Sylvan with the ping enabled in a new post.");

            SylvanMailContent content = ReadMessage(source, body);
            ImmutableArray<PreparedFile> files = await delivery.PrepareFilesAsync(content, ct);
            PreparedMail payload = new PreparedMail(body, files, Prefix(control.Name, Format.Sanitize(source.Author.Username)));
            IDMChannel dm = await delivery.OpenDmAsync(userId, ct);
            return await delivery.PublishAsync(dm, payload, expiry, source.Id, ct);
        }
        catch (Exception error) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            LogFailure(logger, "reply", source.Id, error);
            string detail = error is BotCommandException ? error.Message : "Nothing was sent. Check the draft and write a new post.";
            return new SylvanMailDeliveryOutcome(SylvanMailDeliveryState.Unpublished, detail, ResponseDetails(error));
        }
    }
}