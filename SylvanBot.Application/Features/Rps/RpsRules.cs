namespace SylvanBot.Application.Features.Rps;

public static class RpsRules
{
    public const int InitialRating = 1200;
    public const int LeaderboardMinimum = 5;

    // Each row explains the next four wins clockwise at https://www.umop.com/rps9.htm.
    private static readonly string[][] Wins =
    [
        ["Rock smothers Fire.", "Rock crushes Scissors.", "Rock crushes Human.", "Rock crushes Sponge."],
        ["Fire melts Scissors.", "Fire burns Human.", "Fire burns Sponge.", "Fire burns Paper."],
        ["Scissors cut Human.", "Scissors cut Sponge.", "Scissors cut Paper.", "Scissors swish through Air."],
        ["Human cleans with Sponge.", "Human writes on Paper.", "Human breathes Air.", "Human drinks Water."],
        ["Sponge soaks Paper.", "Sponge holds pockets of Air.", "Sponge absorbs Water.", "Sponge cleans Gun."],
        ["Paper fans Air.", "Paper floats on Water.", "Paper outlaws Gun.", "Paper covers Rock."],
        ["Air evaporates Water.", "Air tarnishes Gun.", "Air erodes Rock.", "Air blows out Fire."],
        ["Water rusts Gun.", "Water erodes Rock.", "Water puts out Fire.", "Water rusts Scissors."],
        ["Gun targets Rock.", "Gun produces Fire.", "Gun outclasses Scissors.", "Gun shoots Human."],
    ];

    public static (int Score, string Reason) Compare(Move challenger, Move opponent)
    {
        var distance = ((int)opponent - (int)challenger + 9) % 9;

        return distance switch
        {
            0 => (1, $"Both chose {challenger}."),
            <= 4 => (2, Wins[(int)challenger][distance - 1]),
            _ => (0, Wins[(int)opponent][8 - distance]),
        };
    }

    public static int RatingChange(int rating, int opponentRating, int score)
    {
        var expected = 1 / (1 + Math.Pow(10, (opponentRating - rating) / 400d));
        var actual = score / 2d;
        return (int)Math.Round(24 * (actual - expected), MidpointRounding.AwayFromZero);
    }
}
