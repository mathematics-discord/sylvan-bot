using SylvanBot.Application.Features.SylvanMail;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class SylvanMailDrafts(DiscordSocketClient client, ILogger logger) : ISylvanMailDrafts
{
    public const string AnonymousEmoji = "\U0001F574";
    public const string SignedEmoji = "\U0001F9CD";
    public const string CancelEmoji = "\u274C";

    public static SylvanMailMessage ReadMessage(IUserMessage source, ulong? guildId)
    {
        ImmutableArray<SylvanMailAttachment> attachments = source
            .Attachments
            .Select(item => new SylvanMailAttachment(item.Url, item.Filename, item.Size, item.IsSpoiler()))
            .ToImmutableArray();

        var unsupported =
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
            guildId,
            source.Content ?? string.Empty,
            attachments,
            unsupported);
    }

    public async Task<DotNext.Optional<SylvanMailMessage>> ReadDraftAsync(
        ulong threadId,
        ulong messageId,
        ulong authorId,
        SylvanMailDraftAction action,
        CancellationToken ct)
    {
        IMessageChannel channel = await MessageChannelAsync(client, threadId, ct, RetryMode.RetryRatelimit);

        if (channel is not IThreadChannel thread)
            return default;

        IMessage fetched = await channel.GetMessageAsync(messageId, CacheMode.AllowDownload, ReactionOptions(ct));

        if (fetched is not IUserMessage source)
            return default;

        var authorMatches = source.Author.Id == authorId && !source.Author.IsBot && !source.Author.IsWebhook;
        var supportedType = source.Type is MessageType.Default or MessageType.Reply;

        if (!authorMatches || !supportedType)
            return default;

        var control = action == SylvanMailDraftAction.SendSigned ? SignedEmoji
            : action == SylvanMailDraftAction.Cancel ? CancelEmoji : AnonymousEmoji;

        var hasMarker = source.Reactions.TryGetValue(new Emoji(control), out ReactionMetadata reaction) && reaction.IsMe;

        if (action != SylvanMailDraftAction.Update && !hasMarker)
            return default;

        var content = source.Content ?? string.Empty;
        SylvanMailReply? reply = SylvanMailReply.Parse(content, client.CurrentUser.Id, replyToBot: false, replyPingEnabled: false);
        var hasReplyPing = source.Type == MessageType.Reply && source.MentionedUserIds.Contains(client.CurrentUser.Id);

        // A body mention prepares a draft without needing the referenced message.
        if (reply is null && hasReplyPing)
        {
            var replyToBot = source.ReferencedMessage?.Author.Id == client.CurrentUser.Id;

            if (!replyToBot && source.Reference?.MessageId.IsSpecified == true)
            {
                IMessage? referenced = await channel.GetMessageAsync(
                    source.Reference.MessageId.Value,
                    CacheMode.AllowDownload,
                    ReactionOptions(ct));

                replyToBot = referenced?.Author.Id == client.CurrentUser.Id;
            }

            reply = SylvanMailReply.Parse(content, client.CurrentUser.Id, replyToBot, replyPingEnabled: true);
        }

        if (reply is null)
        {
            await SetDraftReadyAsync(threadId, messageId, ready: false, ct);

            return new DotNext.Optional<SylvanMailMessage>(ReadMessage(source, thread.GuildId));
        }

        var prefix = action != SylvanMailDraftAction.SendSigned ? "From staff: " : $"From {Format.Sanitize(source.Author.Username)}: ";

        return new DotNext.Optional<SylvanMailMessage>(
            ReadMessage(source, thread.GuildId) with { Content = reply.Content, OutboundPrefix = prefix });
    }

    public async Task SetDraftReadyAsync(ulong threadId, ulong messageId, bool ready, CancellationToken ct)
    {
        using OperationTiming timing = new OperationTiming(logger.ForContext("SourceId", messageId), "sylvanmail.draft_controls", "channel");

        try
        {
            IMessageChannel channel = await MessageChannelAsync(client, threadId, ct, RetryMode.RetryRatelimit);
            timing.Next("message");

            if (await channel.GetMessageAsync(messageId, CacheMode.AllowDownload, ReactionOptions(ct)) is not IUserMessage message)
                return;

            Emoji oldSend = new Emoji("\U0001F4E4");
            timing.Next("reactions");
            List<Task> changes = [];

            if (message.Reactions.TryGetValue(oldSend, out ReactionMetadata oldReaction) && oldReaction.IsMe)
                changes.Add(ChangeReactionAsync(oldSend, add: false));

            foreach (var control in new[] { AnonymousEmoji, SignedEmoji, CancelEmoji })
            {
                Emoji emoji = new Emoji(control);
                var marked = message.Reactions.TryGetValue(emoji, out ReactionMetadata reaction) && reaction.IsMe;

                if (ready == marked)
                    continue;

                changes.Add(ChangeReactionAsync(emoji, ready));
            }

            await Task.WhenAll(changes);

            async Task ChangeReactionAsync(Emoji emoji, bool add)
            {
                using OperationTiming reactionTiming = new OperationTiming(
                    logger
                        .ForContext("SourceId", messageId)
                        .ForContext("Control", emoji.Name),
                    "sylvanmail.draft_reaction",
                    add ? "add" : "remove");

                if (add)

                    await message.AddReactionAsync(emoji, ReactionOptions(ct));

                else

                    await message.RemoveReactionAsync(emoji, client.CurrentUser.Id, ReactionOptions(ct));
            }
        }
        catch (Exception exception)
        {
            LogFailure(logger, "draft reaction", messageId, exception);
        }
    }

    public async Task ClearReactionsAsync(ulong threadId, ulong messageId, CancellationToken ct)
    {
        IMessageChannel channel = await MessageChannelAsync(client, threadId, ct, RetryMode.RetryRatelimit);

        if (await channel.GetMessageAsync(messageId, CacheMode.AllowDownload, ReactionOptions(ct)) is IUserMessage message)
            await message.RemoveAllReactionsAsync(ReactionOptions(ct));
    }

    public async Task MarkDeliveredAsync(SylvanMailMessage message, CancellationToken ct)
    {
        using OperationTiming timing = new OperationTiming(
            logger.ForContext("SourceId", message.SourceMessageId),
            "sylvanmail.delivered_marker",
            "channel");

        try
        {
            IMessageChannel channel = await MessageChannelAsync(
                client,
                message.SourceChannelId,
                ct,
                RetryMode.RetryRatelimit);

            timing.Next("message");

            if (await channel.GetMessageAsync(message.SourceMessageId, CacheMode.AllowDownload, ReactionOptions(ct)) is IUserMessage source)
            {
                timing.Next("clear_reactions");
                await source.RemoveAllReactionsAsync(ReactionOptions(ct));
                timing.Next("success_reaction");
                await source.AddReactionAsync(new Emoji("\u2705"), ReactionOptions(ct));
            }
        }
        catch (Exception exception)
        {
            // The payload was delivered; a failed reaction must never turn it into a failed delivery or cause a resend.
            LogFailure(logger, "success reaction", message.SourceMessageId, exception);
        }
    }

    // Consecutive reaction changes share Discord's rate limits. Wait within the caller's
    // cancellation budget; this policy must not be used for sending message payloads.
    private RequestOptions ReactionOptions(CancellationToken ct) =>
        new RequestOptions
        {
            CancelToken = ct,
            RetryMode = RetryMode.RetryRatelimit,
            // Prefer Discord's precise relative reset over the SDK's HTTP-Date lag estimate.
            UseSystemClock = false,
            RatelimitCallback = info =>
            {
                if (info.Remaining == 0 || info.IsGlobal)

                    logger.Debug(
                        "ModMail reaction request exhausted rate bucket {Bucket}: limit {Limit}, remaining {Remaining}, reset after {ResetAfterMs} ms, retry after {RetryAfter}, global {Global}, estimated lag {LagMs} ms",
                        info.Bucket,
                        info.Limit,
                        info.Remaining,
                        info.ResetAfter?.TotalMilliseconds,
                        info.RetryAfter,
                        info.IsGlobal,
                        info.Lag?.TotalMilliseconds);


                return Task.CompletedTask;
            },
        };
}