using System.ComponentModel.DataAnnotations.Schema;

namespace SylvanBot.Application.Features.Rps;

[Table("rps_matches")]
public sealed class RpsMatch
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public ulong Id { get; init; }

    public ulong GuildId { get; init; }
    public ulong ChannelId { get; init; }
    public ulong? MessageId { get; set; }
    public required string ChallengerName { get; init; }
    public ulong ChallengerId { get; init; }
    public Move ChallengerMove { get; init; }
    public Move? AllegedPlay { get; init; }
    public int OpeningRating { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public MatchStatus Status { get; set; }
    public ulong? OpponentId { get; set; }
    public string? OpponentName { get; set; }
    public Move? OpponentMove { get; set; }
    public int ChallengerBefore { get; set; }
    public int OpponentBefore { get; set; }
    public int Change { get; set; }
    public bool CardClosed { get; set; }

    public void Score(RpsPlayer challenger, RpsPlayer opponent, string opponentName, Move move)
    {
        if (challenger.UserId == opponent.UserId)
            throw new BotCommandException("You can’t play against yourself.");

        OpponentId = opponent.UserId;
        OpponentName = opponentName;
        OpponentMove = move;
        ChallengerBefore = challenger.Rating;
        OpponentBefore = opponent.Rating;

        Change = RpsRules.RatingChange(ChallengerBefore, OpponentBefore, RpsRules.Compare(ChallengerMove, move).Score);
        challenger.Rating += Change;
        opponent.Rating -= Change;
        challenger.Games++;
        opponent.Games++;
    }
}
