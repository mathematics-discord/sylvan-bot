using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Polls;

[Table("polls")]
[Index(nameof(MessageId), IsUnique = true)]
[Index(nameof(Status))]
public sealed class StaffPoll
{
    public const int QuestionLimit = 1000;

    public int Id { get; init; }
    public ulong GuildId { get; init; }
    public ulong ChannelId { get; init; }
    public ulong MessageId { get; init; }
    public ulong AuthorId { get; init; }
    public PollType Type { get; init; }
    public PollStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset EndsAt { get; init; }

    [MaxLength(QuestionLimit)]
    public required string Question { get; init; }

    [ForeignKey(nameof(PollVote.PollId))]
    public ICollection<PollVote> Votes { get; } = new List<PollVote>();

    public void EnsureOpen(DateTimeOffset now)
    {
        if (Status != PollStatus.Open || now >= EndsAt)
            throw new BotCommandException("Voting has ended.");
    }

    public void CastVote(ulong userId, PollChoice choice, Optional<string> comment, DateTimeOffset now)
    {
        EnsureOpen(now);

        if (comment.HasValue != (Type == PollType.PublicWithComments))
            throw new BotCommandException("Use the voting buttons on this poll.");

        string? text = comment.ValueOrDefault?.ReplaceLineEndings(" ").Trim();
        PollVote? vote = Votes.SingleOrDefault(v => v.UserId == userId);

        if (vote is null)
        {
            vote = new PollVote { PollId = Id, UserId = userId };
            Votes.Add(vote);
        }

        vote.Choice = choice;
        vote.Comment = string.IsNullOrEmpty(text) ? null : text;
        vote.VotedAt = now;
    }
}
