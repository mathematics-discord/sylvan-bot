using SylvanBot.Application.Features.Crabs;
using SylvanBot.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;

namespace SylvanBot.Tests.Features.Crabs;

/// <summary>Checks call visibility, reveal boundaries, cooldown, and record wording.</summary>
public sealed class CrabTests
{
    /// <summary>An early attempt leaves the original deadline and record intact.</summary>
    [Test]
    public void ARefusedCallKeepsTheOriginalDeadlineAndPersonalBest()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        DateTimeOffset retryAt = start.AddSeconds(390);
        NavyCall early = new NavyCall(1, retryAt.AddTicks(-1), start, new CrabScore(42));

        early.CheckCooldown().Value.RetryAtUtc.ShouldBe(retryAt);
        early.PersonalBest.Value.ShouldBe(new CrabScore(42));
        (early with { NowUtc = retryAt }).CheckCooldown().HasValue.ShouldBeFalse();
    }

    /// <summary>The displayed deadline rounds up to the first available whole second.</summary>
    /// <param name="milliseconds">Fractional milliseconds in the retry time.</param>
    /// <param name="timestamp">Expected Discord timestamp in seconds.</param>
    [TestCase(0, 390)]
    [TestCase(1, 391)]
    public void CooldownShowsTheFirstAvailableWholeSecond(int milliseconds, int timestamp)
    {
        DateTimeOffset retryAt = DateTimeOffset.UnixEpoch.AddSeconds(390).AddMilliseconds(milliseconds);
        CrabPresentation.Cooldown(retryAt).ShouldBe($"You can call upon the crabs again <t:{timestamp}:R>.");
    }

    /// <summary>Every officer appears once, including over the rare reveal and full deployment.</summary>
    /// <param name="count">Number of officers answering.</param>
    /// <param name="expectedMessages">Public batches required for the draw.</param>
    [TestCase(1, 1)]
    [TestCase(67, 1)]
    [TestCase(68, 2)]
    [TestCase(500, 2)]
    [TestCase(2000, 4)]
    [TestCase(5000, 7)]
    public void EveryCrabIsDelivered(int count, int expectedMessages)
    {
        Navy navy = Navy.Commission(1, _ => 0);

        var crew = Enumerable.Range(count == 1 ? 2 : 1, count)
            .ToArray();

        NavyResult result = navy.Resolve(new NavyCall(42, DateTimeOffset.UnixEpoch), crew);

        Accepted accepted = result switch
        {
            NavyResult.Inspection inspection => new Accepted(inspection.Dispatch, inspection.Officer, default),
            NavyResult.Expedition trip => new Accepted(
                trip.Dispatch,
                new Voyage(trip.Formation, trip.Commander, trip.Manifest, trip.Honours, default),
                default),
            _ => throw new InvalidOperationException(),
        };

        Dictionary<int, Crab> live = [];

        var messages = CrabPresentation.Messages(accepted, "", live, "")
            .ToArray();

        messages.Length.ShouldBe(expectedMessages);
        messages[0].ShouldContain("You have called upon the crabs.");
        messages[0].ShouldContain(count == 1 ? "1 crab has answered" : "crabs have answered");
        messages[0].ShouldContain(count == 1 ? "Service Inspection" : "Grand Armada");
        messages[0].ShouldContain($"{accepted.Dispatch.Score.Cp} CP");
        messages[0].Split("🦀").Length.ShouldBe(Math.Min(count, 67) + 1);
        (string.Concat(messages).Split("🦀").Length - 1).ShouldBe(count);
        messages.ShouldAllBe(message => message.Length <= 2000 && message.Split("🦀").Length <= 901);

        if (count > 67)
            messages[1].ShouldContain("more than 67 crabs was 1 in 420");

        var portrait = CrabPresentation.Messages(accepted, "<:portrait:1234>", live, "")
            .First();

        portrait.ShouldContain("<:portrait:1234>");
        portrait.Split("🦀").Length.ShouldBe(Math.Min(count, 67));
        CrabPresentation.Best(accepted).ShouldBeEmpty();
    }

    /// <summary>A seniority tie-break explains both position sums.</summary>
    [Test]
    public void SeniorityWinExplainsBothSums()
    {
        Navy navy = Navy.Commission(1, _ => 0);
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        CrabScore prior = new CrabScore(1, 512, 3, now.AddHours(-1));
        NavyCall call = new NavyCall(42, now, PersonalBest: prior);
        NavyResult.Inspection inspection = navy.Resolve(call, [2]).Value.ShouldBeOfType<NavyResult.Inspection>();
        Accepted accepted = new Accepted(inspection.Dispatch, inspection.Officer, prior);

        CrabPresentation.Best(accepted).ShouldContain("lower position sum wins on seniority (2 against 3)");
    }
}