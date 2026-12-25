using System.Globalization;
using System.Text;
using SylvanBot.Application.Features.Tickets;

namespace SylvanBot.Features.Tickets;

using static CultureInfo;

[Group("ticket", "Moderator tickets.")]
[DefaultMemberPermissions(GuildPermission.ModerateMembers)]
[RequireContext(ContextType.Guild)]
public sealed class TicketModule(
    TicketCoordinator coordinator,
    TicketEditors editors,
    TicketDeliveryWorker worker,
    TicketReminders reminders,
    IHostApplicationLifetime lifetime,
    ILogger logger) : InteractionModuleBase<IInteractionContext>
{
    [UserCommand("Add Moderation Note")]
    [DefaultMemberPermissions(GuildPermission.ModerateMembers)]
    [RequireUserPermission(GuildPermission.ModerateMembers)]
    [CommandContextType(InteractionContextType.Guild)]
    public Task AddNoteAsync(IUser user) => NoteAsync(user.Id.ToString(InvariantCulture));

    [UserCommand("List Tickets")]
    [DefaultMemberPermissions(GuildPermission.ModerateMembers)]
    [RequireUserPermission(GuildPermission.ModerateMembers)]
    [CommandContextType(InteractionContextType.Guild)]
    public Task ListTicketsAsync(IUser user) => ExecuteAsync(
        (actor, token) => ShowAsync(actor, user.Id.ToString(InvariantCulture), number: null, message: null, page: 1, hidden: false, token),
        ephemeral: true);

    [MessageCommand("Manage Ticket")]
    [DefaultMemberPermissions(GuildPermission.UseApplicationCommands)]
    [CommandContextType(InteractionContextType.Guild)]
    public Task ManageAsync(IMessage message) => ExecuteAsync(async (actor, token) =>
        await DisplayAsync(
            actor,
            await coordinator.ShowAsync(
                actor,
                new TicketMessage(message.Channel.Id, message.Id),
                hidden: false,
                token)));

    [MessageCommand("Approve Ticket")]
    [DefaultMemberPermissions(GuildPermission.ViewAuditLog)]
    [RequireUserPermission(GuildPermission.ViewAuditLog)]
    [CommandContextType(InteractionContextType.Guild)]
    public Task ApproveMessageAsync(IMessage message) => ExecuteAsync(async (actor, token) =>
        await ChangedAsync(await coordinator.ApproveMessageAsync(actor, new TicketMessage(message.Channel.Id, message.Id), token)));

    [MessageCommand("Revert Ticket")]
    [DefaultMemberPermissions(GuildPermission.UseApplicationCommands)]
    [CommandContextType(InteractionContextType.Guild)]
    public Task RevertMessageAsync(IMessage message) => ExecuteAsync(async (actor, token) =>
    {
        try
        {
            await ReplyAsync(await coordinator.RevertAsync(actor, new TicketMessage(message.Channel.Id, message.Id), token));
        }
        finally
        {
            worker.Wake(actor.GuildId);
        }
    });

    [MessageCommand("Hide Ticket")]
    [DefaultMemberPermissions(GuildPermission.UseApplicationCommands)]
    [CommandContextType(InteractionContextType.Guild)]
    public Task HideMessageAsync(IMessage message) => ExecuteAsync(async (actor, token) =>
        await ChangedAsync(
            await coordinator.SetVisibilityAsync(actor, new TicketMessage(message.Channel.Id, message.Id), version: null, hidden: true, token)));

    [SlashCommand("note", "Save a moderator note and publish it to the staff tickets channel.")]
    public Task NoteAsync(
        [Summary("user", "Subject mention or user ID, including departed users.")]
        string user,
        [MaxLength(Ticket.CommentLimit)]
        string? comment = null) => ExecuteAsync(
        async (actor, token) =>
        {
            ulong subject = TicketReference.ParseUser(user);

            if (comment is null)
            {
                await coordinator.PrepareNoteAsync(actor, subject, token);

                await RespondWithModalAsync(
                    $"ticket-note:{actor.GuildId}:{actor.UserId}:{subject}",
                    new TicketCommentModal { Title = "Add ticket note" });
            }
            else

                await ChangedAsync(await coordinator.CreateAsync(actor, subject, comment, token));
        },
        comment is not null);

    [ModalInteraction("ticket-note:*:*:*", ignoreGroupNames: true)]
    public Task SaveNoteAsync(ulong guild, ulong owner, ulong subject, TicketCommentModal modal) => ExecuteAsync(async (actor, token) =>
    {
        RequireOwner(actor, guild, owner);
        await ChangedAsync(await coordinator.CreateAsync(actor, subject, modal.Comment, token));
    });

    [SlashCommand("show", "Look up a user's tickets or one visible ticket number.")]
    public Task ShowAsync(
        string? user = null,
        [Summary("ticket_id", "Ticket ID, not a user ID.")] [MinValue(1)]
        long? ticketId = null,
        string? message = null,
        int page = 1)
        => ExecuteAsync((actor, token) => ShowAsync(actor, user, ticketId, message, page, hidden: false, token), ephemeral: false);

    [SlashCommand("showhidden", "Look up hidden tickets for a user or one ticket number.")]
    public Task ShowHiddenAsync(string? user = null, [MinValue(1)] long? id = null, string? message = null, int page = 1)
        => ExecuteAsync((actor, token) => ShowAsync(actor, user, id, message, page, hidden: true, token), ephemeral: false);

    [SlashCommand("set", "Replace supplied ticket fields.")]
    public Task SetAsync(
        [MinValue(1)]
        long id,
        string? duration = null,
        [MaxLength(Ticket.CommentLimit)]
        string? comment = null,
        [Summary("hidden", "Hide the record and lift its restriction, or restore the record without reapplying it.")]
        bool? hidden = null)
        => ExecuteAsync(async (actor, token) =>
        {
            if (hidden is { } visibility && duration is null && comment is null)
            {
                await ChangedAsync(await coordinator.SetVisibilityAsync(actor, id, version: null, visibility, token));
                return;
            }

            TicketDetails details = TicketDetails.ParseFields(duration, comment);

            (Ticket Ticket, string Response) edit = await coordinator.EditAsync(actor, id, version: null, details, token, hidden);
            await ChangedAsync(edit.Response);
        });

    [SlashCommand("append", "Append text to a ticket, preserving the existing comment.")]
    public Task AppendAsync([MinValue(1)] long id, [MaxLength(Ticket.CommentLimit)] string comment)
        => ExecuteAsync(async (actor, token) => await ChangedAsync(
            await coordinator.AppendAsync(actor, id, comment, token)));

    [SlashCommand("revert", "Lift the ticket's active restriction and keep its record.")]
    public Task RevertAsync([MinValue(1)] long id) => ExecuteAsync(async (actor, token) => await ChangedAsync(
        await coordinator.RevertAsync(actor, id, token)));

    [SlashCommand("hide", "Lift the ticket's restriction, hide its record and remove its Sylvan-authored publications.")]
    public Task HideAsync([MinValue(1)] long id) => ExecuteAsync(async (actor, token) => await ChangedAsync(
        await coordinator.SetVisibilityAsync(actor, id, version: null, hidden: true, token)));

    [ComponentInteraction("ticket:hide:*", ignoreGroupNames: true)]
    public Task HideButtonAsync(long id) => HideAsync(id);

    [ComponentInteraction("ticket:moderation-hide:*:*", ignoreGroupNames: true)]
    public Task HideModerationAsync(long number, int version) => ExecuteAsync(async (actor, token) => await ChangedAsync(
        await coordinator.SetVisibilityAsync(actor, number, version, hidden: true, token)));

    [SlashCommand("top", "Request DM redelivery of the newest ticket in your moderator stack.")]
    public Task TopAsync() => ExecuteAsync(async (actor, token) =>
    {
        TicketCoordinator.RequireStaff(actor, hidden: false);
        bool sent = await reminders.RemindAsync(actor.UserId, token, (IGuildUser)Context.User);
        await ReplyAsync(sent ? "Sent your ticket by DM." : "Your ticket queue is empty. No DM was sent.");
    });

    [SlashCommand("edit", "Open a ticket's existing details in an editor.")]
    public Task EditAsync([MinValue(1)] long id) => OpenEditorAsync(id);

    [ComponentInteraction("ticket:edit:*", ignoreGroupNames: true)]
    public Task EditButtonAsync(long id) => OpenEditorAsync(id);

    [ModalInteraction("ticket-kick-edit:*:*:*:*", ignoreGroupNames: true)]
    public Task SaveKickAsync(ulong guild, ulong interaction, long number, int version, TicketCommentModal modal) =>
        SaveCommentAsync(guild, interaction, number, version, modal.Comment);

    [ModalInteraction("ticket-edit:*:*:*:*", ignoreGroupNames: true)]
    public Task SaveNoteEditAsync(ulong guild, ulong interaction, long number, int version, TicketEditModal modal) =>
        SaveCommentAsync(guild, interaction, number, version, modal.Comment, modal.Hidden);

    [ModalInteraction("ticket-moderation-edit:*:*:*:*", ignoreGroupNames: true)]
    public Task SaveModerationAsync(ulong guild, ulong interaction, long number, int version, TicketModerationEditModal modal) =>
        SaveDetailsAsync(guild, interaction, number, version, modal, review: false);

    [ComponentInteraction("ticket:approve:*:*", ignoreGroupNames: true)]
    public Task ApproveAsync(long number, int version) => ExecuteAsync(async (actor, token) =>
    {
        (Ticket Ticket, string Response) approval = await coordinator.ApproveAsync(actor, number, version, token);
        worker.Wake(Context.Guild!.Id);
        await DisplayAsync(actor, approval.Ticket, approval.Response);
    });

    [SlashCommand("review", "Work through tickets awaiting approval.")]
    public Task ReviewAsync() => ExecuteAsync((actor, token) => QueueAsync(actor, after: 0, token));

    [ComponentInteraction(TicketReviewSummary.ReviewButtonId, ignoreGroupNames: true)]
    public Task OpenReviewAsync() => ReviewAsync();

    [ComponentInteraction("ticket:review-page:*:*", ignoreGroupNames: true)]
    public Task ReviewPageAsync(ulong owner, long after) => ExecuteAsync((actor, token) =>
    {
        RequireReviewOwner(actor, owner);
        return QueueAsync(actor, after, token);
    });

    // Previously posted buttons also carried the navigation verb.
    [ComponentInteraction("ticket:review:*:*:*", ignoreGroupNames: true)]
    public Task ReviewButtonAsync(ulong owner, long after, string action) => action switch
    {
        "skip" or "refresh" or "start" => ReviewPageAsync(owner, after),
        _ => throw new BotCommandException("Unknown review action."),
    };

    [ComponentInteraction("ticket:review-approve:*:*:*", ignoreGroupNames: true)]
    public Task ReviewApproveAsync(ulong owner, long number, int version) => ExecuteAsync(async (actor, token) =>
    {
        RequireReviewOwner(actor, owner);

        try
        {
            (Ticket Ticket, string Response) approval = await coordinator.ApproveAsync(actor, number, version, token);
            await QueueAsync(actor, number, token, approval.Response);
        }
        catch (BotCommandException exception)
        {
            await QueueAsync(actor, number - 1, token, exception.Message);
        }

        worker.Wake(Context.Guild!.Id);
    });

    [ComponentInteraction("ticket:review-open:*:*", ignoreGroupNames: true)]
    public Task ReviewEditAsync(ulong owner, long number) => OpenEditorAsync(number, owner);

    [ModalInteraction("ticket-review-edit:*:*:*:*", ignoreGroupNames: true)]
    public Task SaveReviewAsync(ulong guild, ulong interaction, long number, int version, TicketModerationEditModal modal) =>
        SaveDetailsAsync(guild, interaction, number, version, modal, review: true);

    private static void RequireReviewOwner(TicketActor actor, ulong owner)
    {
        if (actor.UserId != owner)
            throw new BotCommandException("This review belongs to another moderator.");
    }

    private static void RequireOwner(TicketActor actor, ulong guild, ulong owner)
    {
        if (actor.GuildId != guild || actor.UserId != owner)
            throw new BotCommandException("Reopen this editor in the correct server and account.");
    }

    private Task SaveCommentAsync(ulong guild, ulong interaction, long number, int version, string comment, bool? hidden = null) =>
        SubmitAsync(
            guild,
            number,
            interaction,
            async (actor, token) =>
            {
                TicketDetails details = TicketDetails.ParseFields(duration: null, comment);
                (Ticket Ticket, string Response) edit = await coordinator.EditAsync(actor, number, version, details, token, hidden);
                await ChangedAsync(edit.Response);
            });

    private Task SaveDetailsAsync(ulong guild, ulong interaction, long number, int version, TicketModerationEditModal modal, bool review) =>
        SubmitAsync(
            guild,
            number,
            interaction,
            async (actor, token) =>
            {
                if (review && actor is { IsAdministrator: false, CanViewAuditLog: false })
                    throw new BotCommandException("Review requires Administrator or View Audit Log.");

                (Ticket Ticket, string Response) edit = await coordinator.EditAsync(actor, number, version, modal.ReadDetails(), token);
                worker.Wake(guild);

                if (review)
                    await QueueAsync(actor, number - 1, token, edit.Response);
                else
                    await DisplayAsync(actor, edit.Ticket.Hidden ? null : edit.Ticket, edit.Response);
            });

    private Task OpenEditorAsync(long number, ulong? reviewOwner = null) => ExecuteAsync(
        async (actor, token) =>
        {
            if (reviewOwner is { } owner && (owner != actor.UserId || actor is { IsAdministrator: false, CanViewAuditLog: false }))
                throw new BotCommandException("This review editor belongs to another moderator.");

            Ticket ticket = await coordinator.PrepareEditAsync(actor, number, token);

            if (ticket.Comment.Length > Ticket.CommentLimit)

                throw new BotCommandException(
                    $"This historical comment exceeds the editor limit. Use /ticket set id:{number} comment: to replace it.");


            await TicketModals.OpenAsync(editors, Context, ticket, reviewOwner.HasValue);
        },
        defer: false);

    private Task SubmitAsync(ulong guild, long number, ulong interaction, Func<TicketActor, CancellationToken, Task> save)
    {
        if (Context.Guild?.Id != guild)
            throw new BotCommandException("This editor belongs to another server.");

        return editors.SubmitAsync(guild, number, Context.User.Id, interaction, () => ExecuteAsync(save));
    }

    private async Task QueueAsync(TicketActor actor, long after, CancellationToken token, string? outcome = null)
    {
        (Ticket? Ticket, int Ready, int Waiting) queue = await coordinator.ReviewQueueAsync(actor, after, token);
        ComponentBuilder buttons = new ComponentBuilder();
        string content = $"Ready for review: {queue.Ready} · Awaiting details or pending changes: {queue.Waiting}\n{outcome}";

        if (queue.Ticket is { } ticket)
        {
            buttons.WithButton("Approve & next", $"ticket:review-approve:{actor.UserId}:{ticket.Number}:{ticket.Version}", ButtonStyle.Success);
            buttons.WithButton("Edit", $"ticket:review-open:{actor.UserId}:{ticket.Number}");
            buttons.WithButton("Skip", $"ticket:review-page:{actor.UserId}:{ticket.Number}");
            buttons.WithButton("Refresh", $"ticket:review-page:{actor.UserId}:{ticket.Number - 1}");
        }
        else
        {
            content += "\nEnd of this pass. Skipped tickets still await review.";
            buttons.WithButton("Start again", $"ticket:review-page:{actor.UserId}:0");
            buttons.WithButton("Refresh", $"ticket:review-page:{actor.UserId}:{after}");
        }

        await ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = content;
            properties.Embeds = queue.Ticket is { } next ? new[] { TicketPresentation.Describe(next) } : Array.Empty<Embed>();
            properties.Components = buttons.Build();
            properties.AllowedMentions = AllowedMentions.None;
        });
    }

    private async Task ShowAsync(TicketActor actor, string? user, long? number, string? message, int page, bool hidden, CancellationToken token)
    {
        if ((user is null ? 0 : 1) + (number is null ? 0 : 1) + (message is null ? 0 : 1) != 1)
            throw new BotCommandException("Supply exactly one of user:, id:, or message:.");

        if (user is null)
        {
            TicketReference reference = number is { } id ? id : TicketReference.ParseMessageLink(message!, actor.GuildId);
            Ticket? ticket = await coordinator.ShowAsync(actor, reference, hidden, token);

            if (hidden || ticket is null)
                await DisplayAsync(actor, ticket, ephemeral: false);
            else
                await TicketPresentation.ShowAsync(ticket, properties => ModifyOriginalResponseAsync(properties));

            return;
        }

        ulong subject = TicketReference.ParseUser(user);
        (List<Ticket> Items, bool HasMore) result = await coordinator.ListAsync(actor, subject, page, hidden, token);
        StringBuilder text = new StringBuilder();

        foreach (Ticket ticket in result.Items)

            if (ticket.Hidden && !hidden)

                text.AppendLine(InvariantCulture, $"**Hidden:** #{ticket.Number}");

            else
            {
                TicketMessage? publication = TicketPublisher.FindMessage(ticket);

                text.Append(InvariantCulture, $"**#{ticket.Number}** | {TicketPresentation.ActionName(ticket.Action)} | <@{ticket.ModeratorUserId}> ")
                    .AppendLine(
                        publication is null
                            ? string.Empty
                            : $"| {TicketPresentation.Link(actor.GuildId, publication.ChannelId, publication.MessageId)}");
            }


        if (result.Items.Count == 0)
            text.AppendLine("No matching tickets.");

        text.Append(result.HasMore ? $"Next: /ticket {(hidden ? "showhidden" : "show")} user:{subject} page:{page + 1}" : "End of results.");

        Embed embed = new EmbedBuilder()
            .WithTitle($"{(hidden ? "Hidden tickets" : "Tickets")} | {subject} | page {page}")
            .WithDescription(text.ToString())
            .Build();

        await ModifyOriginalResponseAsync(properties =>
        {
            properties.Embed = embed;
            properties.AllowedMentions = AllowedMentions.None;
        });
    }

    private async Task DisplayAsync(TicketActor actor, Ticket? ticket, string? outcome = null, bool ephemeral = true)
    {
        if (ticket is null)
        {
            await ReplyAsync("No matching ticket in this view of this server.");
            return;
        }

        TicketMessage? publication = TicketPublisher.FindMessage(ticket);

        await ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = (outcome is null ? string.Empty : outcome + "\n")
                + TicketPresentation.OperationalDetails(ticket)
                + (publication is null
                    ? string.Empty
                    : $"\n[Jump to ticket message]({
                        TicketPresentation.Link(actor.GuildId, publication.ChannelId, publication.MessageId)
                    })");

            properties.Embed = TicketPresentation.Describe(ticket);
            properties.Components = TicketPresentation.Buttons(ticket, actor);
            properties.AllowedMentions = AllowedMentions.None;
        });

        if (ticket.Comment.Length > TicketPresentation.InlineCommentLimit)
        {
            await using MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(ticket.Comment));
            await FollowupWithFileAsync(stream, $"{ticket.Number}-comment.txt", ephemeral: ephemeral, allowedMentions: AllowedMentions.None);
        }
    }

    private async Task ExecuteAsync(Func<TicketActor, CancellationToken, Task> operation, bool defer = true, bool ephemeral = true)
    {
        using OperationTiming timing = new OperationTiming(logger, "ticket.interaction", "acknowledge");

        if (defer)
            switch (Context.Interaction)
            {
                case IComponentInteraction component when (component.Message.Flags?.HasFlag(MessageFlags.Ephemeral) == true):
                    await component.DeferAsync();
                    break;
                case IComponentInteraction component:
                    await component.DeferLoadingAsync(ephemeral: ephemeral);
                    break;
                case IModalInteraction modal when (modal.Message?.Flags?.HasFlag(MessageFlags.Ephemeral) == true):
                    await modal.DeferAsync();
                    break;
                case IModalInteraction modal:
                    await modal.DeferLoadingAsync(ephemeral: ephemeral);
                    break;
                default:
                    await DeferAsync(ephemeral: ephemeral);
                    break;
            }

        timing.Next("execute");

        if (Context.User is not IGuildUser member || Context.Guild is null)
            throw new BotCommandException("Use this command in a server.");

        TicketActor actor = TicketBoundary.Actor(member);

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);

        if (!defer)
            deadline.CancelAfter(TimeSpan.FromSeconds(2));

        await operation(actor, deadline.Token);
    }

    private async Task ChangedAsync(string result)
    {
        worker.Wake(Context.Guild!.Id);
        await ReplyAsync(result);
    }

    private Task ReplyAsync(string text) => ModifyOriginalResponseAsync(properties =>
    {
        properties.Content = text;
        properties.Embeds = Array.Empty<Embed>();
        properties.Components = new ComponentBuilder().Build();
        properties.AllowedMentions = AllowedMentions.None;
    });
}