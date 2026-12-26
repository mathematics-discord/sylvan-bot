using System.Globalization;
using System.Text;
using Discord.Rest;
using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Features.Tickets;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class MemberMail(
    DiscordSocketClient client,
    MailConfiguration configuration,
    MailClient mail,
    MailCases cases,
    MailSilences silences,
    MailForum forum,
    MailDelivery delivery,
    IHostApplicationLifetime lifetime,
    ILogger logger)
{
    internal const string Unavailable = "ModMail is temporarily unavailable. Your message was not relayed.";

    internal static string TicketLine(ulong guildId, OpeningTicket ticket)
    {
        if (ticket.Hidden)
            return $"**Hidden:** #{ticket.Number}";

        string action = TicketPresentation.ActionName(ticket.Action);
        string line = $"**#{ticket.Number}** | {action} | <@{ticket.ModeratorId}>";

        return ticket.Message.TryGet(out TicketMessage? message)
            ? $"{line} | {TicketPresentation.Link(guildId, message.ChannelId, message.MessageId)}"
            : line;
    }

    internal async Task ReceiveAsync(InboundMail dm, CancellationToken ct)
    {
        if (!mail.IsAuthenticated)
            return;

        if (!mail.IsMainReady || !configuration.Current.TryGet(out SylvanMailSettings? settings))
        {
            await delivery.NotifyAsync(dm.Channel, Unavailable);
            return;
        }

        RestForumChannel destination;
        RestThreadChannel thread;
        PreparedMail payload;
        SylvanMailConversation post;
        bool opening;
        bool ping = false;

        try
        {
            if ((await silences.RefusalAsync(settings.GuildId, dm.UserId, dm.Timestamp, ct)).TryGet(out string? refusal))
            {
                await delivery.NotifyAsync(dm.Channel, refusal);
                return;
            }

            destination = await forum.PrivateForumAsync(settings.GuildId, settings.ForumId, ct);

            try
            {
                ImmutableArray<PreparedFile> files = await delivery.PrepareFilesAsync(dm.Content, ct);

                IGuildUser? member = client.GetGuild(settings.GuildId)?.GetUser(dm.UserId)
                    ?? await ((IGuildChannel)destination).Guild.GetUserAsync(dm.UserId, options: Options(ct));

                string name = member is null ? Format.Sanitize(dm.Username) : $"<@{dm.UserId}>";
                string timestamp = dm.Timestamp.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                payload = new PreparedMail(dm.Content.Text, files, $"[{timestamp}] {name}: ");
            }
            catch (BotCommandException error)
            {
                await delivery.NotifyAsync(dm.Channel, error.Message);
                return;
            }

            mail.RequireMainReady();
            DotNext.Optional<SylvanMailConversation> current = await cases.FindAsync(settings, dm.UserId, ct);
            RestThreadChannel? existing = null;

            if (current.TryGet(out SylvanMailConversation? mapped) && mapped.ThreadId is { } id)
            {
                existing = await forum.FindPostAsync(settings.GuildId, settings.ForumId, id, Options(ct));

                if (existing is not null)
                {
                    ping = await cases.ReceiveAsync(mapped, ct);

                    if (!await forum.OpenForDeliveryAsync(existing, ct))
                        existing = null;
                }

                if (existing is null)
                {
                    await cases.RetireAsync(mapped.Id, ct);
                    current = default;
                }
            }

            opening = existing is null;

            (post, thread) = existing is null
                ? await OpenCaseAsync(settings, destination, dm, current, ct)
                : (current.Value, existing);
        }
        catch (Exception error) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            LogFailure(logger, "inbound preparation", dm.Id, error);
            await delivery.NotifyAsync(dm.Channel, Unavailable);
            return;
        }

        SylvanMailDeliveryOutcome result = await delivery.PublishAsync(thread, payload, default, dm.Id, ct);

        if (result.State == SylvanMailDeliveryState.Delivered)
        {
            Task summary = opening
                ? AttemptAsync(
                    logger,
                    lifetime,
                    "opening tickets",
                    dm.Id,
                    token => SendTicketListAsync(thread, dm.UserId, token))
                : Task.CompletedTask;

            await Task.WhenAll(summary, delivery.NotifyAsync(dm.Channel, "Delivered to the Moderation Team"));
        }
        else
            await Task.WhenAll(
                delivery.NotifyAsync(dm.Channel, result.MemberDetail),
                delivery.ReportAsync(thread, dm.Id, result.StaffDetail, reply: false));

        // A concurrent ping can take the only available send slot on an idle thread.
        if (ping && !opening)
            await forum.PingAsync(settings, thread);

        if (post.Status == SylvanMailStatus.Unresolved && (!opening || post.StatusPending))
            await forum.SyncAsync(post, ct, destination, thread);
    }

    private async Task<(SylvanMailConversation Post, RestThreadChannel Thread)> OpenCaseAsync(
        SylvanMailSettings settings,
        RestForumChannel destination,
        InboundMail dm,
        DotNext.Optional<SylvanMailConversation> current,
        CancellationToken ct)
    {
        if (current.TryGet(out SylvanMailConversation? existing) && existing.CreationStarted)
        {
            RestThreadChannel recovered = await forum.RecoverAsync(destination, existing.Number, ct);
            await cases.RecordThreadAsync(existing, recovered.Id, true, null, ct);

            if (!await forum.OpenForDeliveryAsync(recovered, ct))
                throw new BotCommandException("The recovered post disappeared before relay.");

            return (existing, recovered);
        }

        ForumTag? unresolved = forum.FindStatusTag(destination, SylvanMailStatus.Unresolved);

        if (unresolved is null && destination.Flags.HasFlag(ChannelFlags.RequireTag))
            throw new BotCommandException("The ModMail forum requires the Unresolved tag.");

        ForumTag[] tags = unresolved is { } tag ? [tag] : [];

        EmbedBuilder embed = new EmbedBuilder()
            .WithDescription(
                "Mention Sylvan or reply to Sylvan with the reply ping enabled to prepare a draft. "
                + "Wait for all three controls. Only the author can click \U0001F574 to send anonymously, "
                + "\U0001F9CD to send with their username, or \u274C to cancel. "
                + "Drafts expire after 30 minutes or a restart. Write a new post after cancellation or expiry. "
                + "A lone \U0001F574 confirms anonymous delivery. A lone \U0001F9CD confirms signed delivery. Errors appear here.")
            .AddField("User ID", $"```\n{dm.UserId}\n```")
            .AddField("Username", $"```\n{dm.Username}\n```");

        if (client.GetGuild(settings.GuildId)?.GetUser(dm.UserId) is { } member)
            embed.AddField("Member", member.Mention);

        (string ping, AllowedMentions mentions) = MailForum.StaffMention(settings);
        mail.RequireMainReady();
        ct.ThrowIfCancellationRequested();
        SylvanMailConversation post = await cases.ReserveAsync(settings, dm.UserId, current, ct);
        RestThreadChannel created;
        bool issued = false;

        try
        {
            embed.WithTitle($"Case #{post.Number}");
            Embed starter = embed.Build();
            mail.RequireMainReady();
            ct.ThrowIfCancellationRequested();
            issued = true;

            created = await destination.CreatePostAsync(
                dm.Username,
                archiveDuration: ThreadArchiveDuration.OneWeek,
                text: ping,
                embed: starter,
                options: Options(ct),
                allowedMentions: mentions,
                tags: tags);
        }
        catch (Exception error) when (!issued || Refused(error))
        {
            using CancellationTokenSource cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await cases.ClearReservationAsync(post.Id, cleanup.Token);
            throw;
        }

        // An accepted post must remain recoverable if the mapping save fails.
        if (created.GuildId != settings.GuildId || created.ParentChannelId != destination.Id)
            throw new BotCommandException("Discord returned a post outside the ModMail forum.");

        bool pending = unresolved is null || !created.AppliedTags.Contains(unresolved.Value.Id);
        await cases.RecordThreadAsync(post, created.Id, pending, DateTimeOffset.UtcNow.AddDays(1), ct);
        return (post, created);
    }

    private async Task SendTicketListAsync(RestThreadChannel thread, ulong userId, CancellationToken ct)
    {
        mail.RequireMainReady();
        ulong guildId = thread.GuildId;

        if (!(await cases.OpeningTicketsAsync(guildId, userId, ct)).TryGet(out List<OpeningTicket>? tickets))
            return;

        StringBuilder text = new StringBuilder();

        foreach (OpeningTicket ticket in tickets.Take(10))
            text.AppendLine(TicketLine(guildId, ticket));

        if (tickets.Count == 0)
            text.AppendLine("No matching tickets.");

        text.Append(tickets.Count > 10 ? $"More tickets: /ticket show user:{userId}" : "End of results.");

        Embed embed = new EmbedBuilder()
            .WithTitle($"Tickets | {userId} | page 1")
            .WithDescription(text.ToString())
            .Build();

        await thread.SendMessageAsync(embed: embed, options: Options(ct), allowedMentions: AllowedMentions.None);
    }
}