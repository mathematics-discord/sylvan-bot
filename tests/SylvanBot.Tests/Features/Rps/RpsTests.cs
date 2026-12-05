using SylvanBot.Application.Features.Rps;

namespace SylvanBot.Tests.Features.Rps;

public sealed class RpsTests
{
    [TestCase(Move.Rock, Move.Fire, Move.Scissors, Move.Human, Move.Sponge)]
    [TestCase(Move.Fire, Move.Scissors, Move.Human, Move.Sponge, Move.Paper)]
    [TestCase(Move.Scissors, Move.Human, Move.Sponge, Move.Paper, Move.Air)]
    [TestCase(Move.Human, Move.Sponge, Move.Paper, Move.Air, Move.Water)]
    [TestCase(Move.Sponge, Move.Paper, Move.Air, Move.Water, Move.Gun)]
    [TestCase(Move.Paper, Move.Air, Move.Water, Move.Gun, Move.Rock)]
    [TestCase(Move.Air, Move.Water, Move.Gun, Move.Rock, Move.Fire)]
    [TestCase(Move.Water, Move.Gun, Move.Rock, Move.Fire, Move.Scissors)]
    [TestCase(Move.Gun, Move.Rock, Move.Fire, Move.Scissors, Move.Human)]
    public void WinningPairsHaveTheSameExplanationInEitherOrientation(Move winner, params Move[] beaten)
    {
        RpsRules.Compare(winner, winner).ShouldBe((0.5, $"Both chose {winner}."));
        foreach (Move loser in beaten)
        {
            var (score, reason) = RpsRules.Compare(winner, loser);
            score.ShouldBe(1);
            reason.ShouldStartWith(winner.ToString());
            RpsRules.Compare(loser, winner).ShouldBe((0d, reason));
        }
    }

    [TestCase(Move.Human, Move.Gun, 0, "Gun shoots Human.")]
    [TestCase(Move.Paper, Move.Gun, 1, "Paper outlaws Gun.")]
    public void KnownMatchups(Move challenger, Move opponent, double score, string explanation) =>
        RpsRules.Compare(challenger, opponent).ShouldBe((score, explanation));

    [TestCase(1200, 1200, 1, 12)]
    [TestCase(1200, 1200, 0, -12)]
    [TestCase(1400, 1200, 0.5, -6)]
    [TestCase(1200, 1400, 0.5, 6)]
    public void EloUsesExpectedScore(int before, int opponent, double score, int change) =>
        RpsRules.RatingChange(before, opponent, score).ShouldBe(change);

    [Test]
    public void SelfPlayRecordsTheSecondMoveWithoutChangingRankedStats()
    {
        RpsMatch match = new RpsMatch { ChallengerId = 1, ChallengerName = "Ada", ChallengerMove = Move.Paper };
        RpsPlayer player = new RpsPlayer { UserId = 1, Rating = 1400, Games = 20 };
        match.Score(player, player, "Ada", Move.Gun);

        match.OpponentMove.ShouldBe(Move.Gun);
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
