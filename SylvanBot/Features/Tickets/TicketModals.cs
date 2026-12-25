using SylvanBot.Application.Features.Tickets;

#pragma warning disable MA0048
namespace SylvanBot.Features.Tickets;

internal static class TicketModals
{
    internal static Task OpenAsync(TicketEditors editors, IInteractionContext context, Ticket ticket, bool review = false)
    {
        IDiscordInteraction interaction = context.Interaction;
        string suffix = $"{ticket.GuildId}:{interaction.Id}:{ticket.Number}:{ticket.Version}";
        string title = $"Edit Ticket #{ticket.Number}";
        bool dm = context.Guild is null;

        return editors.OpenAsync(ticket.GuildId, ticket.Number, context.User.Id, interaction.Id, Show);

        Task Show()
        {
            switch (ticket.Action)
            {
                case TicketAction.Note when !dm:
                    return interaction.RespondWithModalAsync(
                        $"ticket-edit:{suffix}",
                        new TicketEditModal { Title = title, Comment = ticket.Comment, Hidden = ticket.Hidden });
                case TicketAction.Note or TicketAction.Kick:
                {
                    string prefix = dm ? "ticket-dm-kick-save" : "ticket-kick-edit";

                    return interaction.RespondWithModalAsync(
                        $"{prefix}:{suffix}",
                        new TicketCommentModal { Title = title, Comment = ticket.Comment });
                }
                default:
                {
                    string action = dm ? "ticket-dm-save" : review ? "ticket-review-edit" : "ticket-moderation-edit";

                    return interaction.RespondWithModalAsync(
                        $"{action}:{suffix}",
                        new TicketModerationEditModal
                        {
                            Title = title,
                            Comment = ticket.Comment,
                            Duration = ticket.DurationSeconds is { } seconds ? $"{seconds} seconds" : "permanent",
                        });
                }
            }
        }
    }
}

public sealed class TicketCommentModal : IModal
{
    public string Title { get; set; } = "Edit ticket";

    [InputLabel("Comment")]
    [ModalTextInput("comment", TextInputStyle.Paragraph, minLength: 1, maxLength: Ticket.CommentLimit)]
    public string Comment { get; set; } = string.Empty;
}

public sealed class TicketEditModal : IModal
{
    public string Title { get; set; } = "Edit ticket";

    [InputLabel("Comment")]
    [ModalTextInput("comment", TextInputStyle.Paragraph, minLength: 1, maxLength: Ticket.CommentLimit)]
    public string Comment { get; set; } = string.Empty;

    [InputLabel("Hidden ticket", "Hidden tickets can only be viewed by senior moderators and administrators.")]
    [ModalCheckbox("hidden")]
    public bool Hidden { get; set; }
}

public sealed class TicketModerationEditModal : IModal
{
    public string Title { get; set; } = "Edit ticket";

    [InputLabel("Comment")]
    [ModalTextInput("comment", TextInputStyle.Paragraph, minLength: 1, maxLength: Ticket.CommentLimit)]
    public string Comment { get; set; } = string.Empty;

    [InputLabel("Duration", "From the original action time; leave blank to retain the current duration.")]
    [ModalTextInput("duration", maxLength: 100)]
    [RequiredInput(false)]
    public string Duration { get; set; } = string.Empty;

    internal TicketDetails ReadDetails() => TicketDetails.ParseFields(string.IsNullOrWhiteSpace(Duration) ? null : Duration, Comment);
}