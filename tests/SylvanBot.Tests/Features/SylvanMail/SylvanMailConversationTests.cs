using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Features.SylvanMail;

namespace SylvanBot.Tests.Features.SylvanMail;

public sealed class SylvanMailConversationTests
{
    [Test]
    public void ReceiveMail_CancelsClosureAndKeepsTheMappedPost()
    {
        SylvanMailConversation conversation = new SylvanMailConversation
        {
            ThreadId = 123, Status = SylvanMailStatus.Resolved, ClosesAt = new DateTimeOffset(2026, 12, 13, 16, 0, 0, TimeSpan.Zero), Closed = true,
        };

        conversation.ReceiveMail().ShouldBeTrue();

        conversation.StatusPending.ShouldBeTrue();
        conversation.Status.ShouldBe(SylvanMailStatus.Unread);
        conversation.ClosesAt.ShouldBeNull();
        conversation.Closed.ShouldBeFalse();
        conversation.ThreadId.ShouldBe(123UL);
    }

    [Test]
    public void ReceiveMail_ChangesToUnreadOnlyOnceUntilStaffWrite()
    {
        SylvanMailConversation post = new SylvanMailConversation();
        post.ReceiveMail().ShouldBeTrue();
        post.StatusPending = false;

        post.ReceiveMail().ShouldBeFalse();
        post.StatusPending.ShouldBeFalse();

        post.MarkRead().ShouldBeTrue();
        post.ReceiveMail().ShouldBeTrue();
        post.Status.ShouldBe(SylvanMailStatus.Unread);
        post.ReceiveMail().ShouldBeFalse();
        post.StatusPending.ShouldBeTrue();
    }

    [Test]
    public void ReceiveMail_ReopeningAnUnreadPostDoesNotCountAsAnotherTransition()
    {
        SylvanMailConversation post = new SylvanMailConversation
        {
            Status = SylvanMailStatus.Unread, Closed = true, ClosesAt = DateTimeOffset.UnixEpoch,
        };

        post.ReceiveMail().ShouldBeFalse();
        post.Closed.ShouldBeFalse();
        post.ClosesAt.ShouldBeNull();
        post.StatusPending.ShouldBeTrue();
    }

    [Test]
    public void InboundIds_RememberTheLast1024DistinctMessagesIncludingRefusals()
    {
        SylvanMailInboundIds ids = new SylvanMailInboundIds();
        const ulong refused = 1;
        ids.Remember(refused).ShouldBeTrue();

        for (ulong id = 2; id <= 1024; id++)
        {
            ids.Remember(id).ShouldBeTrue();
            ids.Remember(refused).ShouldBeFalse();
        }

        ids.Remember(1025).ShouldBeTrue();
        ids.Remember(2).ShouldBeFalse();
        ids.Remember(refused).ShouldBeTrue();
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