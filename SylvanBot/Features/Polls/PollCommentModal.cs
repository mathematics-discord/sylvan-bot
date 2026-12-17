using SylvanBot.Application.Features.Polls;

namespace SylvanBot.Features.Polls;

public sealed class PollCommentModal : IModal
{
    public string Title { get; set; } = "Cast vote";

    [InputLabel("Comment", "Leave blank to vote without a comment.")]
    [ModalTextInput("comment", TextInputStyle.Paragraph, minLength: 0, maxLength: PollVote.CommentLimit)]
    [RequiredInput(false)]
    public string Comment { get; set; } = string.Empty;
}
