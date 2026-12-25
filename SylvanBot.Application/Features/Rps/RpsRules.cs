namespace SylvanBot.Application.Features.Rps;

public static class RpsRules
{
    public const int InitialRating = 1200;
    public const int LeaderboardMinimum = 5;

    public static (int Score, string Reason) Compare(Move challenger, Move opponent) =>
        (challenger, opponent) switch
        {
            _ when challenger == opponent => (1, $"Both chose {challenger}."),
            (Move.Rock, Move.Scissors) => (2, "Rock crushes Scissors."),
            (Move.Scissors, Move.Rock) => (0, "Rock crushes Scissors."),
            (Move.Paper, Move.Rock) => (2, "Paper covers Rock."),
            (Move.Rock, Move.Paper) => (0, "Paper covers Rock."),
            (Move.Scissors, Move.Paper) => (2, "Scissors cut Paper."),
            (Move.Paper, Move.Scissors) => (0, "Scissors cut Paper."),
            _ => throw new ArgumentOutOfRangeException(),
        };

    public static int RatingChange(int rating, int opponentRating, int score)
    {
        double expected = 1 / (1 + Math.Pow(x: 10, (opponentRating - rating) / 400d));
        double actual = score / 2d;
        return (int)Math.Round(24 * (actual - expected), MidpointRounding.AwayFromZero);
    }
}