using SylvanBot.Application.Features.Tickets;

namespace SylvanBot.Features.Tickets;

[RequireContext(ContextType.DM)]
public sealed class TicketDmModule(
    TicketCoordinator coordinator,
    TicketBoundary boundary,
    TicketDeliveryWorker worker,
    TicketEditors editors,
    IHostApplicationLifetime lifetime,
    ILogger logger) : InteractionModuleBase<IInteractionContext>
{
    [ComponentInteraction("ticket-dm-edit:*:*:*", ignoreGroupNames: true)]
    public async Task EditAsync(ulong guildId, ulong ownerId, long number)
    {
        if (Context.User.Id != ownerId
            || Context.Interaction is not IComponentInteraction component
            || component.Message.Author.Id != Context.Client.CurrentUser.Id)
            throw new BotCommandException("This ticket editor belongs to another moderator.");

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        TicketActor actor = await boundary.GetActorAsync(guildId, ownerId, deadline.Token);
        Ticket? ticket = await coordinator.ShowAsync(actor, number, hidden: false, deadline.Token);

        if (ticket is null || ticket.ModeratorUserId != ownerId || !ticket.CanCorrect(actor))
            throw new BotCommandException("This ticket is no longer available to edit.");

        await TicketModals.OpenAsync(editors, Context, ticket);
    }

    [ModalInteraction("ticket-dm-kick-save:*:*:*:*", ignoreGroupNames: true)]
    public Task SaveKickAsync(ulong guildId, ulong session, long number, int version, TicketCommentModal modal)
        => SaveAsync(guildId, session, number, version, new TicketModerationEditModal { Comment = modal.Comment });

    [ModalInteraction("ticket-dm-save:*:*:*:*", ignoreGroupNames: true)]
    public Task SaveAsync(ulong guildId, ulong session, long number, int version, TicketModerationEditModal modal)
        => editors.SubmitAsync(
            guildId,
            number,
            Context.User.Id,
            session,
            async () =>
            {
                ulong ownerId = Context.User.Id;

                if (Context.Interaction is not IModalInteraction interaction
                    || interaction.Message?.Author.Id != Context.Client.CurrentUser.Id)

                    throw new BotCommandException("This ticket editor belongs to another moderator.");


                using OperationTiming timing = new OperationTiming(
                    logger.ForContext("GuildId", guildId).ForContext("UserId", ownerId),
                    "ticket.dm_save",
                    "acknowledge");

                await interaction.DeferAsync();

                timing.Next("actor");

                CancellationToken cancellationToken = lifetime.ApplicationStopping;
                TicketActor actor = await boundary.GetActorAsync(guildId, ownerId, cancellationToken);

                timing.Next("save");

                (Ticket ticket, string result) = await coordinator.EditAsync(actor, number, version, modal.ReadDetails(), cancellationToken);

                timing.Next("response");

                await interaction.ModifyOriginalResponseAsync(properties =>
                {
                    properties.Content = result;
                    properties.Embeds = new[] { TicketPresentation.Describe(ticket) };
                    properties.Components = Buttons(ticket);
                    properties.AllowedMentions = AllowedMentions.None;
                });

                worker.Wake(guildId);
            });

    internal static MessageComponent Buttons(Ticket ticket) => new ComponentBuilder()
        .WithButton("Edit", $"ticket-dm-edit:{ticket.GuildId}:{ticket.ModeratorUserId}:{ticket.Number}", disabled: ticket.Hidden)
        .Build();
}