using SylvanBot.Application.Features.Polls;

namespace SylvanBot.Features.Polls;

public sealed class PollQuestionModal : IModal
{
    public string Title => "Create a poll";

    [InputLabel("Question")]
    [ModalTextInput("question", TextInputStyle.Paragraph, minLength: 1, maxLength: StaffPoll.QuestionLimit)]
    public string Question { get; set; } = string.Empty;
}
