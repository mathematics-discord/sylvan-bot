using System.Net;
using Discord.Net;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.Tickets;

public sealed class TicketReminders(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contexts,
    TicketBoundary boundary,
    TicketCoordinator coordinator,
    ILogger logger)
{
    internal async Task<DotNext.Optional<(ulong GuildId, string Response)>> ReplyAsync(
        SocketMessage message,
        CancellationToken ct)
    {
        var userId = message.Author.Id;
        var channelId = message.Channel.Id;
        var messageId = message.Id;
        var replyTo = message.Reference?.MessageId.GetValueOrDefault();

        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        // bind to the prompt actually delivered
        var prompts =
            from moderator in db.TicketModerators
            join ticket in db.Tickets on moderator.ActiveTicketId equals ticket.Id
            where moderator.UserId == userId
                && moderator.ChannelId == channelId
                && moderator.PromptMessageId < messageId
                && (replyTo == null || moderator.PromptMessageId == replyTo)
                && ticket.ModeratorUserId == userId
                && !ticket.Hidden
                && !ticket.ReminderExempt
                && string.IsNullOrWhiteSpace(ticket.Comment)
            select new { ticket.GuildId, ticket.Number, moderator.PromptRevision };

        var prompt = await prompts.SingleOrDefaultAsync(ct);

        if (prompt?.PromptRevision is not { } version)
            return default;

        TicketDetails details = TicketDetails.ParseReply(message.Content);
        TicketActor actor = await boundary.GetActorAsync(prompt.GuildId, userId, ct);

        (Ticket Ticket, string Response) edit = await coordinator.EditAsync(actor, prompt.Number, version, details, ct);
        return new DotNext.Optional<(ulong, string)>((prompt.GuildId, edit.Response));
    }

    internal async Task<bool> RemindAsync(ulong userId, CancellationToken token, IGuildUser? requester = null)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);
        var force = requester is not null;

        TicketConfiguration? config = requester is null
            ? null
            : await TicketCoordinator.EnabledAsync(db, requester.GuildId, token);

        IQueryable<ulong> enabled = db.TicketConfigurations
            .Where(cfg => cfg.Enabled && cfg.DestinationChannelId != null)
            .Select(cfg => cfg.GuildId);

        IQueryable<Ticket> outstanding = db.Tickets
            .Where(value => value.ModeratorUserId == userId
                && !value.Hidden
                && !value.ReminderExempt
                && value.Pending == null
                && (value.InitialPromptAfterUtc != null
                    || string.IsNullOrWhiteSpace(value.Comment)
                    || (value.Action == TicketAction.Timeout && value.DurationSeconds == null))
                && enabled.Contains(value.GuildId));

        DateTimeOffset now = DateTimeOffset.UtcNow;

        Ticket? ticket = await outstanding
            .Where(value => force || value.InitialPromptAfterUtc == null || value.InitialPromptAfterUtc <= now)
            .OrderByDescending(value => value.InitialPromptAfterUtc != null && !force)
            .ThenByDescending(value => value.CreatedAtUtc)
            .ThenByDescending(value => value.Id)
            .FirstOrDefaultAsync(token);

        if (force && ticket is null)
            return false;

        TicketModerator? moderator = await db.TicketModerators
            .SingleOrDefaultAsync(value => value.UserId == userId, token);

        if (requester is not null && ticket is not null && ticket.GuildId != requester.GuildId)
            throw new BotCommandException("Your newest outstanding ticket is in another server. Request redelivery there.");

        if (moderator is null)
        {
            if (ticket is null)
                return false;

            moderator = new TicketModerator { UserId = userId };
            db.TicketModerators.Add(moderator);
        }

        if (!force && moderator.PromptMessageId is not null && moderator.ChannelId is not null)
        {
            Ticket? old = moderator.ActiveTicketId == ticket?.Id
                ? ticket
                : await db.Tickets
                    .SingleOrDefaultAsync(value => value.Id == moderator.ActiveTicketId && enabled.Contains(value.GuildId), token);

            if (old?.Hidden != false || moderator.NeedsPromptRefresh(old.Version))
            {
                if (old is { Hidden: false })
                {
                    TicketActor viewer = await boundary.GetActorAsync(old.GuildId, userId, token);

                    if (!old.CanCorrect(viewer))
                        old = null;
                }

                if (!await RefreshPromptAsync(db, moderator, old, token))
                    return false;

                moderator.PromptRevision = old?.Version;
            }
        }

        if (ticket is null)
        {
            moderator.ClearDelivery();
            await db.SaveChangesAsync(token);
            return false;
        }

        if (!force && !ticket.InitialPromptPending && !moderator.IsDeliveryDue(ticket.Id, DateTimeOffset.UtcNow))
        {
            await db.SaveChangesAsync(token);
            return false;
        }

        config ??= await TicketCoordinator.EnabledAsync(db, ticket.GuildId, token);
        var interval = config.ReminderIntervalSeconds;

        IGuildUser user = requester
            ?? await boundary.GetMemberAsync(ticket.GuildId, userId, token)
            ?? throw new BotCommandException("The moderator is no longer available.");

        TicketActor actor = TicketBoundary.Actor(user);

        if (!ticket.CanCorrect(actor))
            throw new BotCommandException("You no longer have access to complete this ticket.");

        if (!force)
        {
            if (moderator.ActiveTicketId != ticket.Id)
            {
                moderator.PromptMessageId = null;
                moderator.PromptRevision = null;
            }

            moderator.ActiveTicketId = ticket.Id;
            moderator.NextDeliveryUtc = now.AddSeconds(interval);

            if (ticket.InitialPromptPending)
                ticket.InitialPromptAfterUtc = now.AddSeconds(Math.Min(300, interval));

            await db.SaveChangesAsync(token);
        }

        Embed[] embeds = await PromptEmbedsAsync(db, ticket, token);
        IUserMessage prompt;

        try
        {
            IDMChannel channel = client.GetChannel(moderator.ChannelId ?? 0) as IDMChannel
                ?? await user.CreateDMChannelAsync(TicketBoundary.Options(token));

            prompt = await channel.SendMessageAsync(
                $"**{user.Guild.Name}** · {TicketPresentation.PromptText(ticket)}",
                options: TicketBoundary.Options(token),
                allowedMentions: AllowedMentions.None,
                components: TicketDmModule.Buttons(ticket),
                embeds: embeds);
        }
        catch (HttpException exception) when (exception.HttpCode == HttpStatusCode.Forbidden)
        {
            throw new BotCommandException("Discord refused the DM. Your ticket is still queued.", exception);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            throw new BotCommandException("DM delivery could not be confirmed. Check your DMs before requesting another.", exception);
        }

        moderator.ActiveTicketId = ticket.Id;
        moderator.Version++;
        ticket.InitialPromptAfterUtc = null;
        moderator.NextDeliveryUtc = DateTimeOffset.UtcNow.AddSeconds(interval);
        moderator.ChannelId = prompt.Channel.Id;
        moderator.PromptMessageId = prompt.Id;
        moderator.PromptRevision = ticket.Version;

        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            logger.Warning(exception, "Sent ticket DM {MessageId} but could not save reminder state for moderator {ModeratorId}", prompt.Id, userId);
            throw new BotCommandException("Your ticket DM was sent, but its reminder schedule could not be saved.", exception);
        }

        return true;
    }

    private async Task<Embed[]> PromptEmbedsAsync(BotDbContext db, Ticket ticket, CancellationToken ct)
    {
        Embed main = TicketPresentation.Describe(ticket);

        if (ticket.Complete)
            return [main];

        var related = await db.Tickets
            .AsNoTracking()
            .Where(other => other.GuildId == ticket.GuildId && other.SubjectUserId == ticket.SubjectUserId)
            .Where(other => other.Id != ticket.Id && !other.Hidden)
            .OrderBy(other => other.Number)
            .Select(other => new
            {
                other.Number,
                other.Action,
                other.RoleId,
                other.Status,
                Uncommented = string.IsNullOrWhiteSpace(other.Comment),
                Post = other.Publications
                    .Where(copy => !copy.Removed)
                    .OrderByDescending(copy => copy.Current)
                    .ThenByDescending(copy => copy.MessageId)
                    .Select(copy => new TicketMessage(copy.ChannelId, copy.MessageId))
                    .FirstOrDefault(),
            })
            .ToArrayAsync(ct);

        SocketGuild guild = client.GetGuild(ticket.GuildId);

        IEnumerable<string> entries = related
            .Select(other => TicketPresentation.RelatedTicket(
                ticket.GuildId,
                other.Number,
                other.Post,
                other.Action,
                other.RoleId is { } id ? guild?.GetRole(id)?.Name ?? id.ToString() : string.Empty,
                other.Status,
                other.Uncommented));

        return [main, .. TicketPresentation.RelatedTickets(entries)];
    }

    private async Task<bool> RefreshPromptAsync(BotDbContext db, TicketModerator moderator, Ticket? ticket, CancellationToken token)
    {
        try
        {
            IDMChannel? channel = client.GetChannel(moderator.ChannelId!.Value) as IDMChannel
                ?? await ((IDiscordClient)client.Rest).GetChannelAsync(
                    moderator.ChannelId!.Value,
                    options: TicketBoundary.Options(token)) as IDMChannel;

            if (channel is null)
                return false;

            if (ticket?.Hidden != false)
            {
                await channel.DeleteMessageAsync(moderator.PromptMessageId!.Value, TicketBoundary.Options(token));
            }
            else
            {
                Embed[] embeds = await PromptEmbedsAsync(db, ticket, token);

                await channel.ModifyMessageAsync(
                    moderator.PromptMessageId!.Value,
                    properties =>
                    {
                        properties.Content = ticket.Complete ? "Ticket details saved." : TicketPresentation.PromptText(ticket);
                        properties.Embeds = embeds;
                        properties.Components = TicketDmModule.Buttons(ticket);
                        properties.AllowedMentions = AllowedMentions.None;
                    },
                    TicketBoundary.Options(token));
            }

            return true;
        }
        catch (HttpException exception) when (exception.DiscordCode == DiscordErrorCode.UnknownMessage)
        {
            moderator.PromptMessageId = null;
            moderator.PromptRevision = null;
            moderator.NextDeliveryUtc = null;
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.Warning("Ticket prompt refresh failed for moderator {ModeratorId} ({FailureType})", moderator.UserId, exception.GetType().Name);
            return false;
        }
    }
}