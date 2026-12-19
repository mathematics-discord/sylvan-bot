using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Rps;

[Table("rps_players")]
[PrimaryKey(nameof(UserId))]
public sealed class RpsPlayer
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public ulong UserId { get; init; }

    public int Rating { get; set; } = RpsRules.InitialRating;
    public int Games { get; set; }
}