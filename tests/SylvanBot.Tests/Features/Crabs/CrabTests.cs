using SylvanBot.Application.Features.Crabs;
using SylvanBot.Features.Crabs;

namespace SylvanBot.Tests.Features.Crabs;

public sealed class CrabTests
{
    [Test]
    public void ARefusedCallDoesNotExtendTheCooldownOrChangeTheRecord()
    {
        CrabPlayer player = new CrabPlayer();
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        DateTimeOffset retryAt = start.AddSeconds(390);
        player.Record(42, start).Value.ShouldBe(42);

        player.Record(500, start.AddMinutes(6)).Value.ShouldBe(retryAt);
        player.Record(500, retryAt.AddTicks(-1)).Value.ShouldBe(retryAt);
        player.LastInvokedAt.ShouldBe(start);
        player.PersonalBest.ShouldBe(42);

        player.Record(3, retryAt).Value.ShouldBe(3);
        player.PersonalBest.ShouldBe(42);
        player.LastInvokedAt.ShouldBe(retryAt);
    }

    [TestCase(0, 390)]
    [TestCase(1, 391)]
    public void CooldownShowsTheFirstAvailableWholeSecond(int milliseconds, int timestamp)
    {
        DateTimeOffset retryAt = DateTimeOffset.UnixEpoch.AddSeconds(390).AddMilliseconds(milliseconds);

        CrabPresentation.Cooldown(retryAt).ShouldBe($"You can call upon the crabs again <t:{timestamp}:R>.");
    }

    [TestCase(67, 1)]
    [TestCase(68, 2)]
    [TestCase(500, 2)]
    [TestCase(2000, 4)]
    public void EveryCrabIsDelivered(int count, int expectedMessages)
    {
        var messages = CrabPresentation.Messages(count).ToArray();

        messages.Length.ShouldBe(expectedMessages);
        messages[0].Split("🦀").Length.ShouldBe(68);
        (string.Concat(messages).Split("🦀").Length - 1).ShouldBe(count);
        messages.ShouldAllBe(message => message.Length <= 2000);

        if (count > 67)
            messages[1].ShouldContain("1 in 420");
    }

    [Test]
    public void APlayerTiedWithTheFirstExcludedPlayerGetsFractionalCrabs()
    {
        CrabGame.Standing[] rows = Enumerable.Range(1, 21)
            .Select(i => new CrabGame.Standing((ulong)i, Math.Max(1, 21 - i), 0.075))
            .ToArray();

        var board = CrabPresentation.Leaderboard(rows);

        board.ShouldContain("19. <@19> — 2 crabs");
        board.ShouldContain("20. <@20> — 1.07 crabs");
        board.ShouldNotContain("<@21>");
    }
}