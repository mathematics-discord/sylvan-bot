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
        SylvanMailSilence updated = MailSilences.Change(Post(), silence, $"{minutes}m", now).Silence;
        updated.ShouldBeSameAs(silence);
        updated.StartedAt.ShouldBe(Start);
        updated.ExpiresAt.ShouldBe(now.AddMinutes(minutes));
        updated.EndedAt.ShouldBeNull();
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
        SylvanMailConversation post = Post();
        post.Resolve(Start.AddHours(1));
        MailSilences.Change(post, silence, default, restored).Reopened.HasValue.ShouldBeFalse();
        post.ClosesAt.ShouldBe(Start.AddHours(1));
        SylvanMailSilence[] history = [silence];

        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, Start.AddTicks(-1)));
        history.ShouldContain(SylvanMailSilence.Covering(1, 2, Start));
        history.ShouldContain(SylvanMailSilence.Covering(1, 2, restored.AddTicks(-1)));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, restored));
        silence.EndedAt.ShouldBe(restored);
        silence.Refusal().ShouldContain("<t:1200:R>");
    }

    [Test]
    public void PassiveExpiryLeavesTheRowOpenAndManualRemovalHasNoEffect()
    {
        SylvanMailSilence silence = CreateSilence();
        SylvanMailConversation post = Post();
        post.Resolve(silence.ExpiresAt);
        post.Closed = true;
        SylvanMailSilence[] history = [silence];

        history.ShouldContain(SylvanMailSilence.Covering(1, 2, silence.ExpiresAt.AddTicks(-1)));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, silence.ExpiresAt));

        Should.Throw<BotCommandException>(() => MailSilences.Change(post, silence, default, silence.ExpiresAt))
            .Message.ShouldBe("<@2> can already send messages to ModMail.");

        silence.EndedAt.ShouldBeNull();
        post.Closed.ShouldBeTrue();
        post.Status.ShouldBe(SylvanMailStatus.Resolved);
    }

    [Test]
    public void ResilencingPreservesTheGapForDelayedMessages()
    {
        SylvanMailConversation post = Post();
        DateTimeOffset noon = Start.AddHours(12);
        SylvanMailSilence first = MailSilences.Change(post, default, "1h", noon.AddHours(-1)).Silence;
        post.Resolve(noon);
        post.Closed = true;

        SylvanMailSilence next = MailSilences.Change(post, first, "30m", noon.AddMinutes(10)).Silence;
        first.EndedAt.ShouldBe(noon);
        next.StartedAt.ShouldBe(noon.AddMinutes(10));
        next.ExpiresAt.ShouldBe(noon.AddMinutes(40));
        post.Closed.ShouldBeTrue();

        SylvanMailSilence[] history = [first, next];
        history.ShouldContain(SylvanMailSilence.Covering(1, 2, noon.AddMinutes(-1)));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, noon));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, noon.AddMinutes(5)));
        history.ShouldContain(SylvanMailSilence.Covering(1, 2, noon.AddMinutes(10)));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 2, noon.AddMinutes(40)));
    }

    [Test]
    public void Covering_RequiresTheSameGuildAndSender()
    {
        SylvanMailSilence[] history = [CreateSilence()];
        history.ShouldNotContain(SylvanMailSilence.Covering(3, 2, Start));
        history.ShouldNotContain(SylvanMailSilence.Covering(1, 3, Start));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ManualUnsilenceReopensClosedOrOverduePosts(bool closed)
    {
        SylvanMailConversation post = Post();
        post.Resolve(Start.AddMinutes(5));
        post.Closed = closed;
        post.StatusPending = false;

        MailSilences.Change(post, CreateSilence(), default, Start.AddMinutes(10)).Reopened.Value.ShouldBeSameAs(post);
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
        MailSilences.SilenceMessage(expiry, default).ShouldBe(notice);
        MailSilences.SilenceMessage(expiry, "  ").ShouldBe(notice);
        MailSilences.SilenceMessage(expiry, "Repeated spam").ShouldBe(notice + "\n\nThe reason for this is as follows:\n\nRepeated spam");

        MailSilences.SilenceMessage(DateTimeOffset.MaxValue, new string('x', MailSilences.ReasonLimit))
            .Length.ShouldBeLessThanOrEqualTo(2000);

        ModMailModule.SilenceNotice(1, 2, expiry)
            .ShouldBe(
                "<@1> has temporarily prevented <@2> from sending messages here. This expires <t:3600:R>. To revert this, use `/modmail unsilence` in this thread.");

        ModMailModule.RestorationNotice(1, 2).ShouldBe("<@1> has restored <@2>'s ModMail access.");

        MailSilences.RestoredMessage.ShouldBe(
            "Your ModMail access has been re-instated. Messages you send will now be delivered to the Moderation Team as usual.");
    }

    private static SylvanMailConversation Post() => new SylvanMailConversation { GuildId = 1, UserId = 2 };

    private static SylvanMailSilence CreateSilence() => new SylvanMailSilence
    {
        GuildId = 1, UserId = 2, StartedAt = Start, ExpiresAt = Start.AddHours(1),
    };
}