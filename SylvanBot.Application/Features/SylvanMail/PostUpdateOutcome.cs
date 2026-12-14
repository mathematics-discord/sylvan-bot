namespace SylvanBot.Application.Features.SylvanMail;

public union PostUpdateOutcome(
    PostUpdateOutcome.Updated,
    PostUpdateOutcome.TagPending,
    PostUpdateOutcome.Missing,
    PostUpdateOutcome.Unconfirmed,
    PostUpdateOutcome.AlreadyDue)
{
    public sealed record Updated(Optional<DateTimeOffset> Deadline);

    public sealed record TagPending(Optional<DateTimeOffset> Deadline);

    public sealed record Missing(Optional<DateTimeOffset> Deadline);

    public sealed record Unconfirmed(Optional<DateTimeOffset> Deadline);

    public sealed record AlreadyDue(DateTimeOffset Deadline);
}