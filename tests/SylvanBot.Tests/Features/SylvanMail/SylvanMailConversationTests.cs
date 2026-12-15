using SylvanBot.Application.Features.SylvanMail;

namespace SylvanBot.Tests.Features.SylvanMail;

public sealed class SylvanMailConversationTests
{
    [Test]
    public void ReceiveMail_CancelsClosureAndKeepsTheMappedPost()
    {
        SylvanMailConversation conversation = new SylvanMailConversation
        {
            ThreadId = 123,
            Status = SylvanMailStatus.Resolved,
            ClosesAt = new DateTimeOffset(2026, 12, 13, 16, 0, 0, TimeSpan.Zero),
            Closed = true,
        };

        conversation.ReceiveMail();

        conversation.Status.ShouldBe(SylvanMailStatus.Unread);
        conversation.ClosesAt.ShouldBeNull();
        conversation.Closed.ShouldBeFalse();
        conversation.ThreadId.ShouldBe(123UL);
    }

    [Test]
    public void DiscussionAndRepeatResolution_KeepTheAnnouncedDeadline()
    {
        SylvanMailConversation conversation = new SylvanMailConversation();
        DateTimeOffset deadline = DateTimeOffset.UnixEpoch.AddHours(6);
        conversation.Resolve(deadline);

        conversation.MarkRead().ShouldBeFalse();
        conversation.Status.ShouldBe(SylvanMailStatus.Resolved);
        conversation.ClosesAt.ShouldBe(deadline);

        conversation.Resolve(deadline.AddHours(1));

        conversation.ClosesAt.ShouldBe(deadline);
        conversation.Status.ShouldBe(SylvanMailStatus.Resolved);
    }
}