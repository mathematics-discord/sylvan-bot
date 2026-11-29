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
    ILogger logger)
{
    internal async Task<bool> RemindAsync(
        ulong userId,
        CancellationToken token,
        IGuildUser? requester = null)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);
        var force = requester is not null;

        TicketConfiguration? config = requester is null
            ? null
            : await TicketCoordinator.EnabledAsync(db, requester.GuildId, token);

        IQueryable<ulong> enabled = db.TicketConfigurations
            .Where(config => config.Enabled && config.DestinationChannelId != null)
            .Select(config => config.GuildId);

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

                if (!await RefreshPromptAsync(moderator, old, token))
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

        IUserMessage prompt;

        try
        {
            IDMChannel channel = client.GetChannel(moderator.ChannelId ?? 0) as IDMChannel
                                 ?? await user.CreateDMChannelAsync(TicketBoundary.Options(token));

            prompt = await channel.SendMessageAsync(
                $"**{user.Guild.Name}** · Use **Edit** to review or adjust this ticket.",
                embed: TicketPresentation.Describe(ticket),
                options: TicketBoundary.Options(token),
                allowedMentions: AllowedMentions.None,
                components: TicketDmModule.Buttons(ticket));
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

    private async Task<bool> RefreshPromptAsync(TicketModerator moderator, Ticket? ticket, CancellationToken token)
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

                await channel.DeleteMessageAsync(moderator.PromptMessageId!.Value, TicketBoundary.Options(token));

            else

                await channel.ModifyMessageAsync(
                    moderator.PromptMessageId!.Value,
                    properties =>
                    {
                        properties.Content = ticket.Complete ? "Ticket details saved." : "Use **Edit** to complete this ticket.";
                        properties.Embed = TicketPresentation.Describe(ticket);
                        properties.Components = TicketDmModule.Buttons(ticket);
                        properties.AllowedMentions = AllowedMentions.None;
                    },
                    TicketBoundary.Options(token));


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