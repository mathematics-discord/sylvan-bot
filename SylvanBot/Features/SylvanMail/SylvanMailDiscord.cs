using System.Globalization;
using System.Net;
using System.Text;
using Discord.Net;
using Discord.Rest;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Features.Tickets;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class SylvanMailDiscord(
    DiscordSocketClient client,
    SylvanMailClient mail,
    HttpClient http,
    IDbContextFactory<BotDbContext> contexts,
    ILogger logger) : ISylvanMailDiscord
{
    private const int MaxAttachmentBytes = 8 * 1024 * 1024;

    public void RequireReady(SylvanMailDestinationKind destination)
    {
        if (destination == SylvanMailDestinationKind.MemberDm)

            mail.RequireReady();

        else if (destination != SylvanMailDestinationKind.StaffThread)

            throw new ArgumentOutOfRangeException(nameof(destination));

        else if (client.ConnectionState != ConnectionState.Connected)

            throw new BotCommandException("Not relayed: main Sylvan is disconnected.");
    }

    public async Task<string> InboundPrefixAsync(ulong guildId, SylvanMailMessage message, CancellationToken ct)
    {
        IGuildUser? member;

        try
        {
            member = await client.Rest.GetGuildUserAsync(guildId, message.AuthorId, Options(ct));
        }
        catch (HttpException exception) when (exception.DiscordCode == DiscordErrorCode.UnknownMember)
        {
            member = null;
        }

        var name = member is null ? Format.Sanitize(message.Username) : $"<@{message.AuthorId}>";
        var timestamp = message.Timestamp.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        return $"[{timestamp}] {name}: ";
    }

    public async Task PingAfterGapAsync(
        ulong guildId,
        ulong roleId,
        ulong threadId,
        SylvanMailMessage message,
        IReadOnlyList<SylvanMailSilence> silences,
        CancellationToken ct)
    {
        try
        {
            IMessageChannel dm = await MessageChannelAsync(mail.Client, message.SourceChannelId, ct);
            var before = message.SourceMessageId;

            while (true)
            {
                IEnumerable<IMessage> page = await dm.GetMessagesAsync(
                        before,
                        Direction.Before,
                        limit: 100,
                        CacheMode.AllowDownload,
                        Options(ct))
                    .FlattenAsync();

                var reachedGap = false;
                var oldest = before;

                foreach (IMessage item in page)
                {
                    oldest = Math.Min(oldest, item.Id);

                    if (message.Timestamp - item.Timestamp >= SylvanMailMessage.NotificationGap)
                        reachedGap = true;

                    if (item.Source == MessageSource.User && message.SuppressesStaffPing(item.Author.Id, item.Timestamp, silences))
                        return;
                }

                var reachedStart = oldest == before;

                if (reachedGap || reachedStart)
                {
                    IMessageChannel thread = await MessageChannelAsync(client, threadId, ct);
                    var everyone = roleId == guildId;

                    AllowedMentions mentions =
                        everyone ? new AllowedMentions(AllowedMentionTypes.Everyone) : new AllowedMentions { RoleIds = [roleId] };

                    var text = everyone ? "@everyone" : $"<@&{roleId}>";

                    await AcceptedAsync(() => thread.SendMessageAsync(text, options: Options(ct), allowedMentions: mentions));

                    return;
                }

                before = oldest;
            }
        }
        catch (Exception exception)
        {
            // A ping failure is separate from delivery of the user's message. Never resend the payload for it.
            LogFailure(logger, "inbound gap ping", message.SourceMessageId, exception);
        }
    }

    public async Task<ulong> OpenDmAsync(ulong userId, CancellationToken ct)
    {
        mail.RequireReady();
        RestUser? user = await mail.Client.Rest.GetUserAsync(userId, Options(ct));

        if (user is null)
            throw new BotCommandException("Discord could not resolve the recipient; no reply was sent.");

        RestDMChannel channel = await AcceptedAsync(() => user.CreateDMChannelAsync(Options(ct)));

        return channel.Id;
    }

    public async Task<ulong> SendTextAsync(SylvanMailDestination destination, string text, CancellationToken ct)
    {
        // The DM client can still send a refusal while the main gateway is offline.
        if (destination.Kind == SylvanMailDestinationKind.MemberDm)
            mail.RequireDmReady();
        else
            RequireReady(destination.Kind);

        IMessageChannel channel = await MessageChannelAsync(ClientFor(destination.Kind), destination.ChannelId, ct);

        IUserMessage sent = await AcceptedAsync(() => channel.SendMessageAsync(
            text,
            options: Options(ct),
            allowedMentions: AllowedMentions.None));

        return sent.Id;
    }

    public async Task SendTicketListAsync(ulong guildId, ulong threadId, ulong userId, CancellationToken ct)
    {
        RequireReady(SylvanMailDestinationKind.StaffThread);
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        var enabled = await db.TicketConfigurations
            .AsNoTracking()
            .AnyAsync(config => config.GuildId == guildId && config.Enabled && config.DestinationChannelId != null, ct);

        if (!enabled)
            return;

        List<Ticket> tickets = await db.Tickets
            .AsNoTracking()
            .Where(ticket => ticket.GuildId == guildId && ticket.SubjectUserId == userId)
            .OrderByDescending(ticket => ticket.CreatedAtUtc)
            .ThenByDescending(ticket => ticket.Id)
            .Take(11)
            .ToListAsync(ct);

        var hasMore = tickets.Count > 10;

        if (hasMore)
            tickets.RemoveAt(10);

        IMessageChannel channel = await MessageChannelAsync(client, threadId, ct);

        if (channel is not IThreadChannel thread || thread.GuildId != guildId)
            throw new BotCommandException("The ModMail thread is not available in this server.");

        IGuild guild = thread.Guild;
        StringBuilder text = new StringBuilder();

        foreach (Ticket ticket in tickets)
        {
            if (ticket.Hidden)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"**Hidden:** #{ticket.Number}");
                continue;
            }

            DotNext.Optional<TicketMessage> publication = await FindTicketMessageAsync(guild, ticket, ct);

            text.Append(
                CultureInfo.InvariantCulture,
                $"**#{ticket.Number}** | {TicketPresentation.ActionName(ticket.Action)} | <@{ticket.ModeratorUserId}>");

            if (publication.TryGet(out TicketMessage? message))
                text.Append(CultureInfo.InvariantCulture, $" | {TicketPresentation.Link(guildId, message.ChannelId, message.MessageId)}");

            text.AppendLine();
        }

        if (tickets.Count == 0)
            text.AppendLine("No matching tickets.");

        text.Append(hasMore ? $"More tickets: /ticket show user:{userId}" : "End of results.");

        Embed embed = new EmbedBuilder()
            .WithTitle($"Tickets | {userId} | page 1")
            .WithDescription(text.ToString())
            .Build();

        await AcceptedAsync(() => channel.SendMessageAsync(embed: embed, options: Options(ct), allowedMentions: AllowedMentions.None));
    }

    public async Task<ulong> SendAttachmentAsync(
        SylvanMailDestination destination,
        SylvanMailAttachment attachment,
        byte[] bytes,
        string label,
        CancellationToken ct)
    {
        RequireReady(destination.Kind);
        IMessageChannel channel = await MessageChannelAsync(ClientFor(destination.Kind), destination.ChannelId, ct);
        await using MemoryStream stream = new MemoryStream(bytes, writable: false);
        using FileAttachment file = new FileAttachment(stream, Path.GetFileName(attachment.Filename), isSpoiler: attachment.Spoiler);

        IUserMessage sent = await AcceptedAsync(() => channel.SendFilesAsync(
            [file],
            label,
            options: Options(ct),
            allowedMentions: AllowedMentions.None));

        return sent.Id;
    }

    public async Task<byte[]> DownloadAsync(SylvanMailAttachment attachment, CancellationToken ct)
    {
        // Only Discord attachment hosts. Never log signed URLs, HTTP exception messages or file content.
        var validUrl =
            Uri.TryCreate(attachment.Url, UriKind.Absolute, out Uri? uri)
            && string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            && (
                string.Equals(uri.Host, "cdn.discordapp.com", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Host, "media.discordapp.net", StringComparison.OrdinalIgnoreCase));

        if (!validUrl)
            throw new BotCommandException("Not relayed: an attachment does not use a supported Discord attachment host.");

        try
        {
            using HttpResponseMessage response = await http.GetAsync(
                uri,
                HttpCompletionOption.ResponseHeadersRead,
                ct);

            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxAttachmentBytes)
                throw new BotCommandException("Not relayed: an attachment is unavailable or exceeds 8 MiB.");

            await using Stream source = await response.Content.ReadAsStreamAsync(ct);
            await using MemoryStream destination = new MemoryStream();
            var buffer = new byte[81920];
            var count = await source.ReadAsync(buffer, ct);

            while (count > 0)
            {
                if (destination.Length + count > MaxAttachmentBytes)
                    throw new BotCommandException("Not relayed: an attachment exceeds 8 MiB.");

                await destination.WriteAsync(buffer.AsMemory(start: 0, count), ct);
                count = await source.ReadAsync(buffer, ct);
            }

            return destination.ToArray();
        }
        catch (HttpRequestException ex)
        {
            throw new BotCommandException("Not relayed: an attachment download failed.", ex);
        }
    }

    public async Task<DotNext.Optional<ulong>> ReportAsync(
        SylvanMailMessage source,
        DotNext.Optional<ulong> threadId,
        DotNext.Optional<ulong> receiptId,
        string detail,
        CancellationToken ct)
    {
        var toStaff = source.GuildId is null;

        if (toStaff)

            try
            {
                const string guidance =
                    "If the error describes a problem with your text or attachments, fix it and send a new DM. "
                    + "If ModMail is busy, try again later. For partial or uncertain delivery, or any problem you cannot fix yourself, "
                    + "DM <@203864799870844928> directly or contact another member of staff. Ask them to check what arrived before resending.";

                // Main may be disconnected while the dedicated client can still explain the failure.
                mail.RequireDmReady();
                IMessageChannel dm = await MessageChannelAsync(mail.Client, source.SourceChannelId, ct);

                await AcceptedAsync(() => dm.SendMessageAsync(
                    $"{detail}\n\n{guidance}",
                    options: Options(ct),
                    allowedMentions: AllowedMentions.None));
            }
            catch (Exception exception)
            {
                LogFailure(logger, "user failure notice", source.SourceMessageId, exception);
            }


        if (threadId is not { HasValue: true, Value: var destinationThread })
            return receiptId;

        try
        {
            IMessageChannel channel = await MessageChannelAsync(client, destinationThread, ct);
            var report = $"Delivery error · source `{source.SourceMessageId}`: {detail}";

            if (receiptId is { HasValue: true, Value: var existingReceipt })

                await channel.ModifyMessageAsync(
                    existingReceipt,
                    properties =>
                    {
                        properties.Content = report;
                        properties.AllowedMentions = AllowedMentions.None;
                    },
                    Options(ct));

            else
            {
                MessageReference? reference = toStaff
                    ? null
                    : new MessageReference(source.SourceMessageId, source.SourceChannelId, failIfNotExists: false);

                IUserMessage sent = await AcceptedAsync(() =>
                    channel.SendMessageAsync(
                        report,
                        options: Options(ct),
                        allowedMentions: AllowedMentions.None,
                        messageReference: reference));

                receiptId = new DotNext.Optional<ulong>(sent.Id);
            }
        }
        catch (Exception exception)
        {
            LogFailure(logger, "receipt", source.SourceMessageId, exception);
        }

        return receiptId;
    }

    public async Task<DotNext.Optional<ulong>> AcknowledgeAsync(SylvanMailMessage source, bool first, CancellationToken ct)
    {
        try
        {
            mail.RequireDmReady();
            IMessageChannel channel = await MessageChannelAsync(mail.Client, source.SourceChannelId, ct);

            var text = first
                ? "Your message has been delivered to the senior moderation team. "
                + "We'll get back to you as soon as we can.\n\n"
                + "If you need to correct something, please send another message. "
                + "We can't see any edits or deletions."
                : "Delivered.";

            MessageReference reference = new MessageReference(
                source.SourceMessageId,
                source.SourceChannelId,
                failIfNotExists: false);

            IUserMessage sent = await AcceptedAsync(() =>
                channel.SendMessageAsync(
                    text,
                    options: Options(ct),
                    allowedMentions: AllowedMentions.None,
                    messageReference: reference));

            return new DotNext.Optional<ulong>(sent.Id);
        }
        catch (Exception exception)
        {
            LogFailure(logger, "acknowledgement", source.SourceMessageId, exception);

            return default;
        }
    }

    private static async Task<DotNext.Optional<TicketMessage>> FindTicketMessageAsync(IGuild guild, Ticket ticket, CancellationToken ct)
    {
        IOrderedEnumerable<TicketPublication> publications = ticket.Publications
            .Where(publication => !publication.Removed)
            .OrderByDescending(publication => publication.Current);

        foreach (TicketPublication publication in publications)

            try
            {
                ITextChannel? channel = await guild.GetTextChannelAsync(publication.ChannelId, options: Options(ct));

                if (channel is not null && await channel.GetMessageAsync(publication.MessageId, options: Options(ct)) is not null)
                    return new DotNext.Optional<TicketMessage>(publication.Message());
            }
            catch (HttpException exception) when (exception.HttpCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {
                // A missing or inaccessible publication does not hide the ticket from the list.
            }


        return DotNext.Optional<TicketMessage>.None;
    }

    private DiscordSocketClient ClientFor(SylvanMailDestinationKind destination) => destination switch
    {
        SylvanMailDestinationKind.MemberDm => mail.Client,
        SylvanMailDestinationKind.StaffThread => client,
        _ => throw new ArgumentOutOfRangeException(nameof(destination)),
    };
}