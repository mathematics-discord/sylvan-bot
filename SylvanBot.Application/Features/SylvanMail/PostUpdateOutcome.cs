namespace SylvanBot.Application.Features.SylvanMail;

public union PostUpdateOutcome(
    PostUpdateOutcome.Updated,
    PostUpdateOutcome.TagPending,
    PostUpdateOutcome.Missing,
    PostUpdateOutcome.Unconfirmed,
    PostUpdateOutcome.AlreadyDue)
{
    public Optional<DateTimeOffset> Deadline => Value is Case result ? result.Deadline : default;

    public abstract record Case
    {
        public Optional<DateTimeOffset> Deadline { get; init; }
    }

    public sealed record Updated : Case;

    public sealed record TagPending : Case;

    public sealed record Missing : Case;

    public sealed record Unconfirmed : Case;

    public sealed record AlreadyDue : Case
    {
        public AlreadyDue(DateTimeOffset deadline)
        {
            Deadline = deadline;
        }
    }
}