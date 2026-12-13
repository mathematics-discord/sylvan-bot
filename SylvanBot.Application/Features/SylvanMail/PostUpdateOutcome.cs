namespace SylvanBot.Application.Features.SylvanMail;

public enum PostUpdateOutcome
{
    Updated,
    TagPending,
    Missing,
    Unconfirmed,
    AlreadyDue,
}