using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SylvanBot.Application.Features.Crabs;

[Table("crab_players")]
[PrimaryKey(nameof(GuildId), nameof(UserId))]
public sealed class CrabPlayer
{
    public ulong GuildId { get; init; }
    public ulong UserId { get; init; }
    public DateTimeOffset LastInvokedAt { get; private set; }
    public int PersonalBest { get; private set; }

    public void Record(int count, DateTimeOffset now)
    {
        if (now < LastInvokedAt.AddSeconds(390))
            throw new BotCommandException("You can only call upon the crabs once every 6/7 minutes.");

        LastInvokedAt = now;
        PersonalBest = Math.Max(PersonalBest, count);
    }
}
