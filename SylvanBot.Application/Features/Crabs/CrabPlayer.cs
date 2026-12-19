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

    public CrabCall Record(int count, DateTimeOffset now)
    {
        DateTimeOffset retryAt = LastInvokedAt.AddSeconds(390);

        if (now < retryAt)
            return retryAt;

        LastInvokedAt = now;
        PersonalBest = Math.Max(PersonalBest, count);
        return count;
    }
}