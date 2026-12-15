using SylvanBot.Features.Moderation;

namespace SylvanBot.Tests.Features.Moderation;

public sealed class RapidEditDetectorTests
{
    private sealed class EditClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly EditClock _clock = new EditClock();

    private bool Edit(SpamDetector detector, SpamDetectorOptions options, ulong messageId, int milliseconds)
    {
        _clock.Now = DateTimeOffset.UnixEpoch.AddMilliseconds(milliseconds);
        return detector.ObserveEdit(1, 2, messageId, _clock.Now, options);
    }

    [Test]
    public void ThirdDistinctMessageCountsAtInclusiveBoundaryAfterRepeatEdit()
    {
        SpamDetector detector = new SpamDetector(_clock);
        SpamDetectorOptions options = new SpamDetectorOptions();

        Assert.That(Edit(detector, options, 1, 0), Is.False);
        Assert.That(Edit(detector, options, 1, 1000), Is.False);
        Assert.That(Edit(detector, options, 2, 2000), Is.False);
        Assert.That(Edit(detector, options, 3, 5000), Is.True);
    }

    [Test]
    public void ExpiredMessageDoesNotCountTowardsConfiguredThreshold()
    {
        SpamDetector detector = new SpamDetector(_clock);
        SpamDetectorOptions options = new SpamDetectorOptions { EditedMessageCount = 2, EditWindowSeconds = 2 };

        Assert.That(Edit(detector, options, 1, 0), Is.False);
        Assert.That(Edit(detector, options, 2, 2001), Is.False);
        Assert.That(Edit(detector, options, 3, 3000), Is.True);
    }
}
