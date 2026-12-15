namespace SylvanBot.Features.Moderation;

public sealed record SpamDetectorOptions
{
    public int DistinctChannelThreshold { get; init; } = 4;

    public int RequiredAttachmentCount { get; init; } = 2;
    public int EditedMessageCount { get; init; } = 3;

    public int EditWindowSeconds { get; init; } = 4;

    public int Window { get; init; } = 45;
}