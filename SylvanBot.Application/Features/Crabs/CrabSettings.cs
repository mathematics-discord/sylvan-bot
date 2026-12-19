using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

[Table("crab_settings")]
[PrimaryKey(nameof(GuildId))]
public sealed class CrabSettings
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public ulong GuildId { get; init; }

    public ulong ChannelId { get; set; }
    public ulong MessageId { get; set; }
}