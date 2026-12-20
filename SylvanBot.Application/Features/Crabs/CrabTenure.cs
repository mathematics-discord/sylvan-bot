namespace SylvanBot.Application.Features.Crabs;

public sealed class CrabTenure
{
    public ulong GuildId { get; init; }
    public long Sequence { get; init; }
    public int Holder { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? EndedAtUtc { get; internal set; }
    public ulong? InteractionId { get; init; }
}
