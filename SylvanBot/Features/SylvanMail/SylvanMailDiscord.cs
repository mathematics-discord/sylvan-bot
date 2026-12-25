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
    SylvanMailConfiguration configuration,
    HttpClient http,
    IDbContextFactory<BotDbContext> contexts) : ISylvanMailDiscord
{
    private const int MaxAttachmentBytes = 8 * 1024 * 1024;

    public async Task<string> InboundPrefixAsync(ulong guildId, SylvanMailMessage message, CancellationToken ct)
    {
        mail.RequireMainReady();
        IGuildUser? member = await client.Rest.GetGuildUserAsync(guildId, message.AuthorId, Options(ct));

        string name = member is null ? Format.Sanitize(message.Username) : $"<@{message.AuthorId}>";
        string timestamp = message.Timestamp.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        return $"[{timestamp}] {name}: ";
    }

    public async Task<ulong> OpenDmAsync(ulong userId, CancellationToken ct)
    {
        mail.RequireAuthenticated();
        RestUser? user = await mail.Client.Rest.GetUserAsync(userId, Options(ct));

        if (user is null)
            throw new BotCommandException("Discord could not resolve the recipient; no reply was sent.");

        RestDMChannel channel = await AcceptedAsync(() => user.CreateDMChannelAsync(Options(ct)));

        return channel.Id;
    }

    public async Task SendTextAsync(SylvanMailDestination destination, string text, CancellationToken ct)
    {
        IMessageChannel channel = await MessageChannelAsync(ClientFor(destination.Kind), destination.ChannelId, ct);

        ct.ThrowIfCancellationRequested();
        destination.CheckExpiry();

        await AcceptedAsync(() => channel.SendMessageAsync(
            text,
            options: Options(ct),
            allowedMentions: AllowedMentions.None));
    }

    public async Task SendTicketListAsync(ulong guildId, ulong threadId, ulong userId, CancellationToken ct)
    {
        mail.RequireMainReady();
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        bool enabled = await db.TicketConfigurations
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

        bool hasMore = tickets.Count > 10;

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

    public async Task SendAttachmentAsync(
        SylvanMailDestination destination,
        SylvanMailAttachment attachment,
        byte[] bytes,
        string label,
        CancellationToken ct)
    {
        IMessageChannel channel = await MessageChannelAsync(ClientFor(destination.Kind), destination.ChannelId, ct);
        await using MemoryStream stream = new MemoryStream(bytes, writable: false);
        using FileAttachment file = new FileAttachment(stream, Path.GetFileName(attachment.Filename), isSpoiler: attachment.Spoiler);

        ct.ThrowIfCancellationRequested();
        destination.CheckExpiry();

        await AcceptedAsync(() => channel.SendFilesAsync(
            [file],
            label,
            options: Options(ct),
            allowedMentions: AllowedMentions.None));
    }

    public async Task<byte[]> DownloadAsync(SylvanMailAttachment attachment, CancellationToken ct)
    {
        // Only Discord attachment hosts. Never log signed URLs, HTTP exception messages or file content.
        bool validUrl =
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
            byte[] buffer = new byte[81920];
            int count = await source.ReadAsync(buffer, ct);

            while (count > 0)
            {
                if (destination.Length + count > MaxAttachmentBytes)
                    throw new BotCommandException("Not relayed: an attachment exceeds 8 MiB.");

                await destination.WriteAsync(buffer.AsMemory(start: 0, count), ct);
                count = await source.ReadAsync(buffer, ct);
            }

            if (destination.Length != attachment.Size)
                throw new BotCommandException("The attachment size changed during download. No content was sent.");

            return destination.ToArray();
        }
        catch (HttpRequestException ex)
        {
            throw new BotCommandException("Not relayed: an attachment download failed.", ex);
        }
    }

    public DotNext.Optional<string> ResponseDetails(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is HttpException http)
                return FormatResponse((int)http.HttpCode, (int?)http.DiscordCode, http.Reason);

        return default;
    }

    public async Task ReportAsync(ulong threadId, ulong sourceId, string detail, bool reply, CancellationToken ct)
    {
        mail.RequireMainReady();
        IMessageChannel channel = await MessageChannelAsync(client, threadId, ct);

        if (channel is not RestThreadChannel thread || !configuration.IsDestination(thread.GuildId, thread.ParentChannelId))
            return;

        MessageReference? reference = reply ? new MessageReference(sourceId, threadId, failIfNotExists: false) : null;

        await channel.SendMessageAsync(
            $"Delivery error · source `{sourceId}`: {detail}",
            options: Options(ct),
            allowedMentions: AllowedMentions.None,
            messageReference: reference);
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

    private DiscordSocketClient ClientFor(SylvanMailDestinationKind destination)
    {
        if (destination == SylvanMailDestinationKind.MemberDm)
        {
            mail.RequireAuthenticated();
            return mail.Client;
        }

        mail.RequireMainReady();
        return client;
    }
}