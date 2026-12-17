using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Polls;

[Table("poll_votes")]
[PrimaryKey(nameof(PollId), nameof(UserId))]
public sealed class PollVote
{
    public const int CommentLimit = 200;

    public int PollId { get; init; }
    public ulong UserId { get; init; }
    public PollChoice Choice { get; set; }
    public DateTimeOffset VotedAt { get; set; }

    [MaxLength(CommentLimit)]
    public string? Comment { get; set; }
}
