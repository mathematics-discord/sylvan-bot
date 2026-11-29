using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Rps;

[Table("rps_players")]
[PrimaryKey(nameof(GuildId), nameof(UserId))]
public sealed class RpsPlayer
{
    public ulong GuildId { get; init; }
    public ulong UserId { get; init; }
    public int Rating { get; set; } = RpsRules.InitialRating;
    public int Games { get; set; }
}