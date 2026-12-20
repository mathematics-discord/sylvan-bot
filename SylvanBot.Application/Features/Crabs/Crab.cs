namespace SylvanBot.Application.Features.Crabs;

public sealed record Crab(ulong GuildId, int ServiceNumber, int TiePosition, int CareerHigh)
{
    public long Expeditions { get; init; }
    public long Inspections { get; init; }
    public long Commands { get; init; }
    public long GrandFleetCommands { get; init; }
    public long GrandArmadaCommands { get; init; }
    public int LargestForce { get; init; }
    public Optional<DateTimeOffset> FirstSeenUtc { get; init; }

    public Optional<string> Name { get; init; }
    public Optional<ulong> NamedBy { get; init; }
    public Optional<DateTimeOffset> NamedAtUtc { get; init; }
    public long NameRevision { get; init; }
}
