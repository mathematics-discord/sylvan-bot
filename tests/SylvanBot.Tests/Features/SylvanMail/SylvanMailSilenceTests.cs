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
        SylvanMailSilence[] history = [silence];

        history.ShouldContain(SylvanMailSilence.Covering(1, 2, Start.AddMinutes(2)));
        history.ShouldContain(SylvanMailSilence.Covering(1, 2, now.AddMinutes(minutes).AddTicks(-1)));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, now.AddMinutes(minutes)));
    }

    [Test]
    public void ManualRestoration_BlocksOnlyMessagesSentDuringTheSilence()
    {
        SylvanMailSilence silence = CreateSilence();
        DateTimeOffset restored = Start.AddMinutes(20);
        silence.End(restored);
        silence.End(Start.AddHours(1));
        SylvanMailSilence[] history = [silence];

        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, Start.AddTicks(-1)));
        history.ShouldContain(SylvanMailSilence.Covering(1, 2, Start));
        history.ShouldContain(SylvanMailSilence.Covering(1, 2, restored.AddTicks(-1)));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, restored));
        silence.EndedAt.ShouldBe(restored);
        silence.Refusal().ShouldContain("<t:1200:R>");
    }

    [Test]
    public void LateMaintenance_LeavesExpiryExactAndRefusesQueuedMail()
    {
        SylvanMailSilence silence = CreateSilence();
        SylvanMailSilence[] history = [silence];
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, silence.ExpiresAt));
        silence.End(silence.ExpiresAt.AddMinutes(1));

        silence.EndedAt.ShouldBe(silence.ExpiresAt);
        history.ShouldContain(SylvanMailSilence.Covering(1, 2, silence.ExpiresAt.AddTicks(-1)));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, silence.ExpiresAt));
        silence.Refusal().ShouldBe("Your message has not been delivered. Please try again <t:3600:R>.");
    }

    [Test]
    public void Covering_RequiresTheSameGuildAndSender()
    {
        SylvanMailSilence[] history = [CreateSilence()];
        history.ShouldNotContain(SylvanMailSilence.Covering(3, 2, Start));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 3, Start));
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

        SylvanMailSilences.SilenceMessage(DateTimeOffset.MaxValue, new string('x', SylvanMailSilences.ReasonLimit))
            .Length.ShouldBeLessThanOrEqualTo(2000);

        ModMailModule.SilenceNotice(1, 2, expiry)
            .ShouldBe(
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