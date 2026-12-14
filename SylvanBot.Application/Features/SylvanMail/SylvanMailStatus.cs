namespace SylvanBot.Application.Features.SylvanMail;

public enum SylvanMailStatus
{
    Unread = 0,

    // v1.4.7 used 1 for both auto-adopted and genuinely unresolved posts.
    // Leave those rows untouched until a DM or a moderator sets a new status.
    LegacyUnresolved = 1,

    Resolved = 2,
    Unresolved = 3,
}