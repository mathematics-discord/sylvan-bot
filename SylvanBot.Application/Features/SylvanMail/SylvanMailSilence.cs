using SylvanBot.Application.Features.Tickets;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailSilence
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required ulong GuildId { get; init; }

    public required ulong UserId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? EndedAt { get; private set; }

    public static DateTimeOffset ParseExpiry(string duration, DateTimeOffset now)
    {
        try
        {
            TicketDetails details = TicketDetails.ParseFields(duration, comment: null);

            if (details.Expiry(now) is { } expiry)
                return expiry;
        }
        catch (BotCommandException exception)
        {
            throw new BotCommandException("Enter a positive, temporary duration such as `30m` or `1 day 8 hours`.", exception);
        }

        throw new BotCommandException("ModMail silences cannot be permanent.");
    }

    public bool Covers(DateTimeOffset timestamp) => StartedAt <= timestamp && timestamp < (EndedAt ?? ExpiresAt);

    public void End(DateTimeOffset now) => EndedAt ??= now < ExpiresAt ? now : ExpiresAt;
}