using Discord.Net;
using Discord.Rest;
using SylvanBot.Application.Features.SylvanMail;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class MailDelivery(MailClient mail, IHostApplicationLifetime lifetime, ILogger logger) : IDisposable
{
    private readonly HttpClient _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

    public void Dispose() => _http.Dispose();

    internal static bool IsUserMessage(IUserMessage message) =>
        message is { Author.IsBot: false, Author.IsWebhook: false, Source: MessageSource.User };

    internal static SylvanMailContent ReadMessage(IUserMessage source, string content)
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

        return new SylvanMailContent(content, attachments, unsupported);
    }

    internal async Task<IDMChannel> OpenDmAsync(ulong userId, CancellationToken ct)
    {
        mail.RequireAuthenticated();

        SocketDMChannel? cached = mail.Client.DMChannels
            .FirstOrDefault(dm => dm.Recipient.Id == userId);

        if (cached is not null)
            return cached;

        RestUser user = await mail.Client.Rest.GetUserAsync(userId, Options(ct))
            ?? throw new BotCommandException("Discord could not resolve the recipient; no reply was sent.");

        return await user.CreateDMChannelAsync(Options(ct));
    }

    internal async Task<ImmutableArray<PreparedFile>> PrepareFilesAsync(SylvanMailContent content, CancellationToken ct)
    {
        if (content.ValidationError().TryGet(out string? error))
            throw new BotCommandException(error);

        if (content.Attachments.IsEmpty)
            return [];

        ImmutableArray<PreparedFile>.Builder files = ImmutableArray.CreateBuilder<PreparedFile>(content.Attachments.Length);

        foreach (SylvanMailAttachment attachment in content.Attachments)
        {
            byte[] bytes = await DownloadAsync(attachment, ct);
            files.Add(new PreparedFile(Path.GetFileName(attachment.Filename), attachment.Spoiler, bytes));
        }

        return files.MoveToImmutable();
    }

    internal async Task<SylvanMailDeliveryOutcome> PublishAsync(
        IMessageChannel channel,
        PreparedMail payload,
        DotNext.Optional<DateTimeOffset> expiresAt,
        ulong sourceId,
        CancellationToken ct)
    {
        int confirmed = 0;
        bool sending = false;

        void BeforeSend()
        {
            if (channel is IDMChannel)
                mail.RequireAuthenticated();
            else
                mail.RequireMainReady();

            ct.ThrowIfCancellationRequested();

            if (confirmed == 0 && expiresAt.TryGet(out DateTimeOffset deadline) && deadline <= DateTimeOffset.UtcNow)
                throw new BotCommandException("The draft expired. Write a new post.");

            sending = true;
        }

        try
        {
            foreach (string text in payload.Chunks)
            {
                BeforeSend();
                await channel.SendMessageAsync(payload.Prefix + text, options: Options(ct), allowedMentions: AllowedMentions.None);
                sending = false;
                confirmed++;
            }

            foreach (PreparedFile part in payload.Files)
            {
                await using MemoryStream stream = new MemoryStream(part.Bytes, writable: false);
                using FileAttachment file = new FileAttachment(stream, part.Name, isSpoiler: part.Spoiler);
                BeforeSend();
                await channel.SendFilesAsync([file], payload.Prefix, options: Options(ct), allowedMentions: AllowedMentions.None);
                sending = false;
                confirmed++;
            }

            return SylvanMailDeliveryOutcome.Complete;
        }
        catch (Exception error) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            LogFailure(logger, "delivery", sourceId, error);

            string reason = error switch
            {
                RateLimitedException => "Discord rate-limited the request. No automatic retry.",
                HttpException => "Discord refused the request. No automatic retry.",
                BotCommandException => error.Message,
                _ => "No automatic resend.",
            };

            return SylvanMailDeliveryOutcome.FromFailure(confirmed, sending && !Refused(error), reason, ResponseDetails(error));
        }
    }

    internal Task<bool> NotifyAsync(ulong userId, string text) =>
        AttemptAsync(
            logger,
            lifetime,
            "access notice",
            userId,
            async ct =>
            {
                IDMChannel dm = await OpenDmAsync(userId, ct);
                await dm.SendMessageAsync(text, options: Options(ct), allowedMentions: AllowedMentions.None);
            });

    internal Task<bool> NotifyAsync(IDMChannel dm, string text, CancellationToken ct = default) =>
        AttemptAsync(
            logger,
            lifetime,
            "member notice",
            dm.Id,
            token =>
            {
                mail.RequireAuthenticated();
                return dm.SendMessageAsync(text, options: Options(token), allowedMentions: AllowedMentions.None);
            },
            ct);

    internal Task<bool> ReportAsync(RestThreadChannel thread, ulong sourceId, string detail, bool reply, CancellationToken ct = default) =>
        AttemptAsync(
            logger,
            lifetime,
            "staff notice",
            sourceId,
            token =>
            {
                mail.RequireMainReady();

                return thread.SendMessageAsync(
                    $"Delivery error · source `{sourceId}`: {detail}",
                    options: Options(token),
                    allowedMentions: AllowedMentions.None,
                    messageReference: reply ? new MessageReference(sourceId, thread.Id, failIfNotExists: false) : null);
            },
            ct);

    private async Task<byte[]> DownloadAsync(SylvanMailAttachment attachment, CancellationToken ct)
    {
        // Only Discord attachment hosts. Never log signed URLs, HTTP exception messages or file content.
        if (!Uri.TryCreate(attachment.Url, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host is not ("cdn.discordapp.com" or "media.discordapp.net"))
            throw new BotCommandException("Not relayed: an attachment does not use a supported Discord attachment host.");

        try
        {
            using HttpResponseMessage response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > SylvanMailContent.MaxAttachmentBytes)
                throw new BotCommandException("Not relayed: an attachment is unavailable or exceeds 8 MiB.");

            await using Stream source = await response.Content.ReadAsStreamAsync(ct);
            // The validated declaration bounds both the allocation and the read.
            byte[] bytes = new byte[attachment.Size];
            int count = await source.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct);

            if (count != bytes.Length || await source.ReadAsync(new byte[1], ct) != 0)
                throw new BotCommandException("The attachment size changed during download. No content was sent.");

            return bytes;
        }
        catch (HttpRequestException ex)
        {
            throw new BotCommandException("Not relayed: an attachment download failed.", ex);
        }
    }
}