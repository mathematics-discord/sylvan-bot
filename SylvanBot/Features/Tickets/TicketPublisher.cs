using System.Net;
using System.Text;
using Discord.Net;
using Discord.Rest;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.Tickets;

public sealed class TicketPublisher(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contexts,
    ILogger logger)
{
    public static TicketMessage? FindMessage(Ticket ticket)
    {
        TicketPublication? reference = ticket.Publications
            .Where(reference => !reference.Removed)
            .OrderByDescending(reference => reference.Current)
            .FirstOrDefault();

        return reference?.Message();
    }

    internal static bool IsRefusal(HttpStatusCode status) =>
        status is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError and not HttpStatusCode.RequestTimeout;

    internal async Task<bool> SynchronizeAsync(ulong guildId, long id, CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);

        TicketConfiguration config = await db.TicketConfigurations
            .SingleAsync(value => value.GuildId == guildId, token);

        Ticket ticket = await db.Tickets
            .SingleAsync(value => value.GuildId == guildId && value.Id == id, token);

        var changed = false;

        try
        {
            if (!config.Enabled && !ticket.Hidden)
                return changed;

            foreach (TicketPublication copy in ticket.Publications.Where(copy => NeedsSynchronization(ticket, copy)))
            {
                try
                {
                    await UpdateCopyAsync(ticket, copy, token);
                }
                catch (HttpException exception) when (exception.DiscordCode == DiscordErrorCode.UnknownMessage)
                {
                    MarkRemoved(copy);
                }

                await db.SaveChangesAsync(token);
                changed = true;
            }

            if (ticket.SendUncertain
                || !config.Enabled
                || ticket.Hidden
                || ticket.Publications.Any(copy => copy is { Current: true, Removed: false }))
                return changed;

            ITextChannel destination = await GetChannelAsync(guildId, config.PublicationChannel(ticket), token);
            ticket.SendUncertain = true;
            await db.SaveChangesAsync(token);
            IUserMessage sent;

            try
            {
                sent = await SendAsync(destination, ticket, token);
            }
            catch (Exception exception) when (exception is RateLimitedException || exception is HttpException http && IsRefusal(http.HttpCode))
            {
                ticket.SendUncertain = false;
                await db.SaveChangesAsync(token);
                throw;
            }
            catch (Exception exception)
            {
                logger.Warning(
                    exception,
                    "Send unconfirmed for ticket {TicketNumber} in guild {GuildId}, channel {ChannelId}",
                    ticket.Number,
                    guildId,
                    destination.Id);

                token.ThrowIfCancellationRequested();
                return changed;
            }

            ticket.Publications.Add(
                new TicketPublication
                {
                    ChannelId = destination.Id,
                    MessageId = sent.Id,
                    Current = true,
                    Revision = ticket.Version,
                    Format = TicketPublicationFormat.Embed,
                });

            ticket.SendUncertain = false;

            try
            {
                await db.SaveChangesAsync(token);
            }
            catch (Exception exception)
            {
                logger.Warning(
                    exception,
                    "Could not record ticket {TicketNumber} posted in guild {GuildId}, channel {ChannelId}, message {MessageId}",
                    ticket.Number,
                    guildId,
                    destination.Id,
                    sent.Id);

                token.ThrowIfCancellationRequested();
                return changed;
            }

            await ForwardToModMailAsync(db, ticket, sent, token);

            return true;
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            logger.Warning(exception, "Publication failed for ticket {TicketId} in guild {GuildId}", ticket.Id, guildId);

            return changed;
        }
    }

    private static bool NeedsSynchronization(Ticket ticket, TicketPublication copy) =>
        !copy.Removed
        && (copy.ApprovalReactionCleanupPending
            || ticket.Hidden
            || !copy.Current
            || copy.Revision != ticket.Version);

    private static void MarkRemoved(TicketPublication reference)
    {
        reference.Removed = true;
        reference.Current = false;
        reference.ApprovalReactionCleanupPending = false;
    }

    private async Task ForwardToModMailAsync(BotDbContext db, Ticket ticket, IUserMessage message, CancellationToken token)
    {
        try
        {
            var threads = from conversation in db.SylvanMailConversations
                join settings in db.SylvanMailSettings on conversation.GuildId equals settings.GuildId
                where conversation.GuildId == ticket.GuildId
                      && conversation.UserId == ticket.SubjectUserId
                      && conversation.ForumId == settings.ForumId
                      && !conversation.Retired
                      && conversation.ThreadId != null
                select new { settings.ForumId, ThreadId = conversation.ThreadId.Value };

            var post = await threads.SingleOrDefaultAsync(token);

            if (post is null)
                return;

            RequestOptions options = TicketBoundary.Options(token);
            SocketGuild guild = client.GetGuild(ticket.GuildId);

            if (guild?.GetChannel(post.ForumId) is not IForumChannel forum
                || guild.EveryoneRole.Permissions.Administrator
                || forum.GetPermissionOverwrite(guild.EveryoneRole)?.ViewChannel != PermValue.Deny)
                throw new BotCommandException("Ticket forwards require a private ModMail forum.");

            if (await client.Rest.GetChannelAsync(post.ThreadId, options) is RestThreadChannel { IsLocked: false } thread
                && thread.ParentChannelId == forum.Id
                && thread.Id != message.Channel.Id)
            {
                MessageReference forward = new MessageReference(
                    message.Id,
                    message.Channel.Id,
                    ticket.GuildId,
                    referenceType: MessageReferenceType.Forward);

                await thread.SendMessageAsync(messageReference: forward, allowedMentions: AllowedMentions.None, options: options);
            }
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            logger.Warning(exception, "Could not forward ticket {TicketId} from message {MessageId} to ModMail", ticket.Id, message.Id);
        }
    }

    private async Task UpdateCopyAsync(Ticket ticket, TicketPublication copy, CancellationToken token)
    {
        ITextChannel channel = await GetChannelAsync(ticket.GuildId, copy.ChannelId, token);
        RequestOptions options = TicketBoundary.Options(token);

        if (copy.Format == TicketPublicationFormat.Unknown)
        {
            IMessage? message = await channel.GetMessageAsync(copy.MessageId, options: options);

            if (message is null)
            {
                MarkRemoved(copy);
                return;
            }

            if (message.Author.Id != client.CurrentUser.Id)
                throw new BotCommandException("Sylvan can only change messages it authored.");

            copy.Format = message.Flags?.HasFlag(MessageFlags.ComponentsV2) == true
                ? TicketPublicationFormat.ComponentsV2
                : TicketPublicationFormat.Embed;
        }

        if (ticket.Hidden || !copy.Current || copy.Format != TicketPublicationFormat.Embed)
        {
            await channel.DeleteMessageAsync(copy.MessageId, options);
            MarkRemoved(copy);
            return;
        }

        if (copy.ApprovalReactionCleanupPending)
        {
            try
            {
                await client.Rest.RemoveAllReactionsAsync(copy.ChannelId, copy.MessageId, options);
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                logger.Warning(exception, "Could not clear approval reactions on ticket message {MessageId}", copy.MessageId);
            }

            copy.ApprovalReactionCleanupPending = false;
        }

        await UpdateAsync(channel, copy.MessageId, ticket, token);
        copy.Revision = ticket.Version;
    }

    private async Task<ITextChannel> GetChannelAsync(ulong guildId, ulong channelId, CancellationToken token)
    {
        IGuild guild = (IGuild?)client.GetGuild(guildId) ?? await client.Rest.GetGuildAsync(guildId, TicketBoundary.Options(token));

        return await guild.GetTextChannelAsync(channelId, options: TicketBoundary.Options(token))
               ?? throw new BotCommandException("The tickets channel is unavailable.");
    }

    private async Task<IUserMessage> SendAsync(IMessageChannel channel, Ticket ticket, CancellationToken token)
    {
        RequestOptions options = TicketBoundary.Options(token);
        Embed embed = TicketPresentation.Describe(ticket);

        if (ticket.Comment.Length <= TicketPresentation.InlineCommentLimit)
            return await channel.SendMessageAsync(embed: embed, options: options, allowedMentions: AllowedMentions.None);

        await using MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(ticket.Comment));

        return await channel.SendFileAsync(
            stream,
            $"{ticket.Number}-comment.txt",
            embed: embed,
            options: options,
            allowedMentions: AllowedMentions.None);
    }

    private async Task UpdateAsync(IMessageChannel channel, ulong messageId, Ticket ticket, CancellationToken token)
    {
        await using MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(ticket.Comment));

        await channel.ModifyMessageAsync(
            messageId,
            properties =>
            {
                properties.Content = string.Empty;
                properties.Embeds = new[] { TicketPresentation.Describe(ticket) };
                properties.Components = new ComponentBuilder().Build();

                properties.Attachments = ticket.Comment.Length > TicketPresentation.InlineCommentLimit
                    ? new[] { new FileAttachment(stream, $"{ticket.Number}-comment.txt") }
                    : Array.Empty<FileAttachment>();

                properties.AllowedMentions = AllowedMentions.None;
            },
            TicketBoundary.Options(token));
    }
}