using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Features.SylvanMail;

namespace SylvanBot.Tests.Features.SylvanMail;

public sealed class SylvanMailSilenceTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    [TestCase("30m", 1800)]
    [TestCase("1 week 4 hours", 619200)]
    [TestCase("1M", 2592000)]
    public void ParseExpiry_UsesTicketDurations(string duration, int seconds) =>
        SylvanMailSilence.ParseExpiry(duration, Start).ShouldBe(Start.AddSeconds(seconds));

    [TestCase("")]
    [TestCase("0m")]
    [TestCase("-1h")]
    [TestCase("permanent")]
    [TestCase("p")]
    [TestCase("30m, reason")]
    [TestCase("tomorrow")]
    [TestCase("9223372036854775807 seconds")]
    public void ParseExpiry_RequiresAFiniteDuration(string duration) =>
        Should.Throw<BotCommandException>(() => SylvanMailSilence.ParseExpiry(duration, Start));

    [TestCase(5)]
    [TestCase(120)]
    public void ReplaceExpiry_UsesNewDeadlineAndStillCoversEarlierMail(int minutes)
    {
        SylvanMailSilence silence = CreateSilence();
        DateTimeOffset now = Start.AddMinutes(10);
        silence.ExpiresAt = SylvanMailSilence.ParseExpiry($"{minutes}m", now);

        silence.Covers(Start.AddMinutes(2)).ShouldBeTrue();
        silence.Covers(now.AddMinutes(minutes).AddTicks(-1)).ShouldBeTrue();
        silence.Covers(now.AddMinutes(minutes)).ShouldBeFalse();
    }

    [Test]
    public void ManualRestoration_BlocksOnlyMessagesSentDuringTheSilence()
    {
        SylvanMailSilence silence = CreateSilence();
        DateTimeOffset restored = Start.AddMinutes(20);
        silence.End(restored);
        silence.End(Start.AddHours(1));

        silence.Covers(Start.AddTicks(-1)).ShouldBeFalse();
        silence.Covers(Start).ShouldBeTrue();
        silence.Covers(restored.AddTicks(-1)).ShouldBeTrue();
        silence.Covers(restored).ShouldBeFalse();
        silence.EndedAt.ShouldBe(restored);
    }

    [Test]
    public void LateMaintenance_LeavesExpiryExactAndRefusesQueuedMail()
    {
        SylvanMailSilence silence = CreateSilence();
        silence.Covers(silence.ExpiresAt).ShouldBeFalse();
        silence.End(silence.ExpiresAt.AddMinutes(1));
        silence.EndedAt.ShouldBe(silence.ExpiresAt);

        SylvanMailOperation operation = new SylvanMailOperation { GuildId = 1, AuthorId = 2, ToStaff = true };
        operation.RefuseIfSilenced(silence.ExpiresAt.AddSeconds(-1), [silence]).ShouldBeTrue();
        operation.State.ShouldBe(SylvanMailDeliveryState.Silenced);
        operation.Detail.ShouldBe("Your message has not been delivered. Please try again <t:3600:R>.");
        operation.RecoverInterruptedAttempt().ShouldBeFalse();
        operation.Deliveries.ShouldBeEmpty();
        operation.AcknowledgementStarted.ShouldBeFalse();
    }

    [TestCase(1, 2, false)]
    [TestCase(1, 3, true)]
    [TestCase(3, 2, true)]
    public void Silence_DoesNotAffectRepliesOtherUsersOrOtherGuilds(int guild, int author, bool toStaff)
    {
        SylvanMailOperation operation = new SylvanMailOperation { GuildId = (ulong)guild, AuthorId = (ulong)author, ToStaff = toStaff };
        operation.RefuseIfSilenced(Start, [CreateSilence()]).ShouldBeFalse();
        operation.State.ShouldBe(SylvanMailDeliveryState.Saved);
    }

    [Test]
    public void StaffPing_OnlyRecentUnblockedMailFromTheSenderSuppressesIt()
    {
        SylvanMailMessage current = new SylvanMailMessage(10, 11, 2, Start.AddHours(2), "member", null, "hello", [], false);
        SylvanMailSilence[] silences = [CreateSilence()];
        current.SuppressesStaffPing(2, Start.AddMinutes(59), silences).ShouldBeFalse();
        current.SuppressesStaffPing(2, Start.AddHours(1), silences).ShouldBeTrue();
        current.SuppressesStaffPing(3, Start.AddHours(1), silences).ShouldBeFalse();
        current.SuppressesStaffPing(2, Start.AddHours(-1), silences).ShouldBeFalse();
    }

    [Test]
    public void Restoration_ReopensClosedPostsAndPreservesFutureClosures()
    {
        SylvanMailConversation post = new SylvanMailConversation();
        post.Resolve(Start.AddHours(1));
        post.ReopenIfClosed(Start).ShouldBeFalse();
        post.ClosesAt.ShouldBe(Start.AddHours(1));

        post.Closed = true;
        post.ReopenIfClosed(Start.AddHours(2)).ShouldBeTrue();
        post.Closed.ShouldBeFalse();
        post.ClosesAt.ShouldBeNull();
        post.Status.ShouldBe(SylvanMailStatus.Unresolved);
        post.StatusPending.ShouldBeTrue();
    }

    [Test]
    public void Notices_UseExactCopyAndOnlyIncludeANonblankReasonInTheDm()
    {
        const string notice = "You have been temporarily prevented from sending messages to ModMail. This will expire <t:3600:R>.";
        DateTimeOffset expiry = Start.AddHours(1);
        SylvanMailSilences.SilenceMessage(expiry, default).ShouldBe(notice);
        SylvanMailSilences.SilenceMessage(expiry, "  ").ShouldBe(notice);
        SylvanMailSilences.SilenceMessage(expiry, "Repeated spam").ShouldBe(notice + "\n\nThe reason for this is as follows:\n\nRepeated spam");
        SylvanMailSilences.SilenceMessage(DateTimeOffset.MaxValue, new string('x', SylvanMailSilences.ReasonLimit)).Length.ShouldBeLessThanOrEqualTo(2000);
        ModMailModule.SilenceNotice(1, 2, expiry).ShouldBe(
            "<@1> has temporarily prevented <@2> from sending messages here. This expires <t:3600:R>. To revert this, use `/modmail unsilence` in this thread.");
        ModMailModule.RestorationNotice(1, 2).ShouldBe("<@1> has restored <@2>'s ModMail access.");
        SylvanMailSilences.ExpiredMessage(2).ShouldBe("<@2>'s ModMail silence has expired. They can send messages again.");
        SylvanMailSilences.RestoredMessage.ShouldBe(
            "Your ModMail access has been re-instated. Messages you send will now be delivered to the Moderation Team as usual.");
    }

    private static SylvanMailSilence CreateSilence() => new SylvanMailSilence
    {
        GuildId = 1, UserId = 2, StartedAt = Start, ExpiresAt = Start.AddHours(1),
    };
}