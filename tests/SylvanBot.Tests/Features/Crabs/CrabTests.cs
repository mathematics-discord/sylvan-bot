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
        player.Record(42, start);

        Should.Throw<BotCommandException>(() => player.Record(500, start.AddMinutes(6)));
        player.Record(3, start.AddSeconds(390));

        player.PersonalBest.ShouldBe(42);
        player.LastInvokedAt.ShouldBe(start.AddSeconds(390));
    }

    [TestCase(67, 1)]
    [TestCase(68, 2)]
    [TestCase(500, 2)]
    [TestCase(2000, 4)]
    public void EveryCrabIsDelivered(int count, int expectedMessages)
    {
        string[] messages = CrabPresentation.Messages(count).ToArray();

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
