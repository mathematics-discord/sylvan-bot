using SylvanBot.Application.Features.Rps;

namespace SylvanBot.Tests.Features.Rps;

public sealed class RpsTests
{
    [TestCase(Move.Rock, Move.Scissors, "Rock crushes Scissors.")]
    [TestCase(Move.Scissors, Move.Paper, "Scissors cut Paper.")]
    [TestCase(Move.Paper, Move.Rock, "Paper covers Rock.")]
    public void WinningPairsHaveTheSameExplanationInEitherOrientation(Move winner, Move loser, string reason)
    {
        RpsRules.Compare(winner, winner).ShouldBe((1, $"Both chose {winner}."));
        RpsRules.Compare(winner, loser).ShouldBe((2, reason));
        RpsRules.Compare(loser, winner).ShouldBe((0, reason));
    }

    [TestCase(1200, 1200, 2, 12)]
    [TestCase(1200, 1200, 0, -12)]
    [TestCase(1400, 1200, 1, -6)]
    [TestCase(1200, 1400, 1, 6)]
    public void EloUsesExpectedScore(int before, int opponent, int score, int change) =>
        RpsRules.RatingChange(before, opponent, score).ShouldBe(change);

    [Test]
    public void SelfPlayRecordsTheSecondMoveWithoutChangingRankedStats()
    {
        RpsMatch match = new RpsMatch { ChallengerId = 1, ChallengerName = "Ada", ChallengerMove = Move.Paper };
        RpsPlayer player = new RpsPlayer { UserId = 1, Rating = 1400, Games = 20 };
        match.Score(player, player, "Ada", Move.Rock);

        match.OpponentMove.ShouldBe(Move.Rock);
        match.OpponentId.ShouldBe(player.UserId);
        (match.ChallengerBefore, match.OpponentBefore, match.Change).ShouldBe((1400, 1400, 0));
        (player.Rating, player.Games).ShouldBe((1400, 20));
    }

    [Test]
    public void ChallengerPlayingOtherGamesAfterOpeningSettlesFromCurrentRating()
    {
        RpsMatch match = new RpsMatch { ChallengerName = "Ada", ChallengerMove = Move.Paper, OpeningRating = 1200 };
        RpsPlayer challenger = new RpsPlayer { Rating = 1400, Games = 20 };
        RpsPlayer opponent = new RpsPlayer { UserId = 2 };
        match.Score(challenger, opponent, "Bea", Move.Paper);

        (match.ChallengerBefore, match.OpponentBefore, match.Change).ShouldBe((1400, 1200, -6));
        (challenger.Rating, opponent.Rating).ShouldBe((1394, 1206));
        (challenger.Games, opponent.Games).ShouldBe((21, 1));
        match.OpponentMove.ShouldBe(Move.Paper);
    }
}