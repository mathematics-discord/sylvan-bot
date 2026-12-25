using System.Diagnostics;
using SylvanBot.Application.Features.SylvanMail;

namespace SylvanBot.Features.SylvanMail;

internal sealed record InboundMail(
    ulong Id,
    IDMChannel Channel,
    ulong UserId,
    DateTimeOffset Timestamp,
    string Username,
    SylvanMailContent Content) : MailWork(Id)
{
    public long QueuedAt { get; } = Stopwatch.GetTimestamp();
}