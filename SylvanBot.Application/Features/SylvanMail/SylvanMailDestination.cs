#pragma warning disable MA0048
namespace SylvanBot.Application.Features.SylvanMail;

public sealed record SylvanMailDestination(SylvanMailDestinationKind Kind, ulong ChannelId, DateTimeOffset? ExpiresAt = null)
{
    public void CheckExpiry()
    {
        if (ExpiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow)
            throw new BotCommandException("The draft expired. Write a new post.");
    }
}