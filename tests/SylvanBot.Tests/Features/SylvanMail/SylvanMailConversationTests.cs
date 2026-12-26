using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Features.SylvanMail;

namespace SylvanBot.Tests.Features.SylvanMail;

public sealed class SylvanMailConversationTests
{
    [Test]
    public void OnlyTheFirstDmAfterEachResolutionPings()
    {
        SylvanMailConversation post = new SylvanMailConversation { ThreadId = 123, Status = SylvanMailStatus.Unresolved };

        post.ReceiveMail().ShouldBeFalse();
        post.Resolve();
        post.ReceiveMail().ShouldBeTrue();
        post.ThreadId.ShouldBe(123UL);
        post.Status.ShouldBe(SylvanMailStatus.Unresolved);
        post.StatusPending.ShouldBeTrue();
        post.ReceiveMail().ShouldBeFalse();
        post.StatusPending.ShouldBeTrue();

        post.StatusPending = false;
        post.ReceiveMail().ShouldBeFalse();
        post.StatusPending.ShouldBeFalse();

        post.Resolve();
        post.ReceiveMail().ShouldBeTrue();
    }

    [TestCase(null)]
    [TestCase((SylvanMailStatus)42)]
    public void ADirectMessageLeavesUnmanagedPostsAlone(SylvanMailStatus? status)
    {
        SylvanMailConversation post = new SylvanMailConversation { Status = status };
        post.ReceiveMail().ShouldBeFalse();
        post.Status.ShouldBe(status);
        post.StatusPending.ShouldBeFalse();
    }

    [Test]
    public void ResolveImmediatelyStopsRefreshAndManualReopeningKeepsTheNextDmQuiet()
    {
        SylvanMailConversation post = new SylvanMailConversation { NextRefreshAt = DateTimeOffset.UnixEpoch };

        post.Resolve();
        post.Status.ShouldBe(SylvanMailStatus.Resolved);
        post.StatusPending.ShouldBeTrue();
        post.NextRefreshAt.ShouldBeNull();

        post.Unresolve();
        post.Status.ShouldBe(SylvanMailStatus.Unresolved);
        post.ReceiveMail().ShouldBeFalse();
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
}