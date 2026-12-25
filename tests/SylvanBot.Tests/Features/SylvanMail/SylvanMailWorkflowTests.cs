using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Features.SylvanMail;
using static SylvanBot.Application.Features.SylvanMail.SylvanMailReply;

namespace SylvanBot.Tests.Features.SylvanMail;

public sealed class SylvanMailWorkflowTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    [Test]
    public void OpeningHistoryShowsOnlyTheNumberForHiddenTickets()
    {
        OpeningTicket hidden = new OpeningTicket(123, true, TicketAction.Ban, 42, new TicketMessage(5, 6));
        MemberMail.TicketLine(1, hidden).ShouldBe("**Hidden:** #123");
    }

    [Test]
    public void OpeningHistoryKeepsVisibleTicketsWithOrWithoutASavedLink()
    {
        OpeningTicket visible = new OpeningTicket(123, false, TicketAction.Note, 42, default);
        const string details = "**#123** | Note | <@42>";
        MemberMail.TicketLine(1, visible).ShouldBe(details);

        OpeningTicket linked = visible with { Message = new TicketMessage(5, 6) };
        MemberMail.TicketLine(1, linked).ShouldBe(details + " | https://discord.com/channels/1/5/6");
    }

    [Test]
    public void UnmappedDiscussionCannotPrepareADraft()
    {
        MailRead read = MailRead.Apply(default);
        read.Mapped.ShouldBeFalse();
        read.Changed.HasValue.ShouldBeFalse();
    }

    [TestCase(SylvanMailStatus.Unresolved)]
    [TestCase(SylvanMailStatus.Resolved)]
    [TestCase(SylvanMailStatus.LegacyUnresolved)]
    [TestCase(null)]
    public void MappedDiscussionAllowsDraftsWithoutTakingPendingWork(SylvanMailStatus? status)
    {
        SylvanMailConversation post = new SylvanMailConversation { Status = status, StatusPending = true };
        MailRead read = MailRead.Apply(post);

        read.Mapped.ShouldBeTrue();
        read.Changed.HasValue.ShouldBeFalse();
        post.Status.ShouldBe(status);
        post.StatusPending.ShouldBeTrue();
    }

    [Test]
    public void FirstDiscussionReturnsTheChangedPostForSyncEvenWithoutATrigger()
    {
        SylvanMailConversation post = new SylvanMailConversation { Status = SylvanMailStatus.Unread, ThreadId = 10 };
        MailRead read = MailRead.Apply(post);

        read.Mapped.ShouldBeTrue();
        read.Changed.Value.Id.ShouldBe(post.Id);
        read.Changed.Value.ThreadId.ShouldBe(10UL);
        read.Changed.Value.Status.ShouldBe(SylvanMailStatus.Unresolved);
        read.Changed.Value.StatusPending.ShouldBeTrue();
        Parse("discussion", 42, false, false).HasValue.ShouldBeFalse();
        MailRead.Apply(post).Changed.HasValue.ShouldBeFalse();
        post.StatusPending.ShouldBeTrue();
    }

    [TestCase("\U0001F574", "From staff: ")]
    [TestCase("\U0001F9CD", "From alice: ")]
    public void VerifiedReceiptDeterminesAttribution(string emoji, string prefix) =>
        Prefix(emoji, "alice").ShouldBe(prefix);

    [TestCase(Cancel)]
    [TestCase("unknown")]
    public void OnlySendControlsHaveAttribution(string control) =>
        Should.Throw<ArgumentOutOfRangeException>(() => Prefix(control, "alice"));

    [Test]
    public void CancellationOrSendConsumesTheDraftOnce()
    {
        Dictionary<ulong, DraftStatus> drafts = new Dictionary<ulong, DraftStatus> { [1] = DraftStatus.Pending };
        Consume(drafts, 2, Expires(Start), Start).ShouldBeFalse();
        Consume(drafts, 1, Expires(Start), Start).ShouldBeTrue();
        Pending(drafts, 1, Expires(Start), Start).ShouldBeFalse();
        Consume(drafts, 1, Expires(Start), Start).ShouldBeFalse();
    }

    [Test]
    public void RestartExcludesOlderMessagesEvenWithinTheDraftWindow()
    {
        CanRegister(Start.AddMilliseconds(-1), Start, Start).ShouldBeFalse();
        CanRegister(Start, Start, Start).ShouldBeTrue();
        CanRegister(Start, Start, Start.AddMinutes(30)).ShouldBeFalse();
    }

    [Test]
    public void DraftExpiresExactlyThirtyMinutesAfterCreation()
    {
        DateTimeOffset end = Start.AddMinutes(30);
        Dictionary<ulong, DraftStatus> drafts = new Dictionary<ulong, DraftStatus> { [1] = DraftStatus.Pending };
        Consume(drafts, 1, Expires(Start), end).ShouldBeFalse();
        Consume(drafts, 1, Expires(Start), end.AddTicks(-1)).ShouldBeTrue();
    }

    [Test]
    public void ReopeningAnArchivedUnreadThreadSchedulesRepairWithoutAnotherPing()
    {
        SylvanMailConversation post = new SylvanMailConversation { Status = SylvanMailStatus.Unread };
        post.ReceiveMail(needsReopen: true).ShouldBeFalse();
        post.StatusPending.ShouldBeTrue();
    }

    [Test]
    public void SignedReplyReservesSpaceForTheUsernameInEachChunk()
    {
        string prefix = Prefix(Signed, "alice");

        string[] chunks = SylvanMailContent.SplitContent(new string('a', 2300), 2000 - prefix.Length)
            .ToArray();

        chunks.Length.ShouldBe(2);
        chunks[0].Length.ShouldBe(1988);
        chunks[1].Length.ShouldBe(312);
    }

    [Test]
    public void TextPartsLeaveRoomForAttributionAndKeepSurrogatePairsTogether()
    {
        string prefix = Prefix(Signed, "alice");
        int limit = 2000 - prefix.Length;
        string body = new string('a', limit - 1) + "\U0001F9CD" + new string('b', 311);

        string[] chunks = SylvanMailContent.SplitContent(body, limit)
            .ToArray();

        chunks.Length.ShouldBe(2);
        chunks[0].Length.ShouldBe(limit - 1);
        chunks[1].StartsWith("\U0001F9CD", StringComparison.Ordinal).ShouldBeTrue();
        string.Concat(chunks).ShouldBe(body);
    }

    [Test]
    public void ReopeningCancelsAnAlreadySelectedClosure()
    {
        SylvanMailConversation post = new SylvanMailConversation();
        post.Resolve(Start);
        (post.ClosesAt <= Start).ShouldBeTrue();
        post.ReceiveMail();
        (post.ClosesAt <= Start).ShouldBeFalse();
        post.Resolve(Start);
        post.ReopenIfClosed(Start).ShouldBeTrue();
        (post.ClosesAt <= Start).ShouldBeFalse();
    }

    [Test]
    public void AmbiguousFirstWriteReportsZeroConfirmedAndKeepsDiagnosticsPrivate()
    {
        SylvanMailDeliveryOutcome result = SylvanMailDeliveryOutcome.FromFailure(0, true, string.Empty, "HTTP 500");
        result.State.ShouldBe(SylvanMailDeliveryState.Uncertain);
        result.MemberDetail.ShouldContain("0 confirmed parts");
        result.MemberDetail.ShouldNotContain("HTTP");
        result.StaffDetail.ShouldContain("HTTP 500");
    }
}