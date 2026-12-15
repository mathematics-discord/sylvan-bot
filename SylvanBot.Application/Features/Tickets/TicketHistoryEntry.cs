namespace SylvanBot.Application.Features.Tickets;

public sealed class TicketHistoryEntry
{
    internal TicketHistoryEntry(
        int sequence,
        string action,
        ulong? moderatorId,
        DateTimeOffset? timestamp,
        long? durationSeconds,
        string? historicalText = null,
        string? description = null)
    {
        Sequence = sequence;
        Action = action;
        ModeratorId = moderatorId;
        Timestamp = timestamp;
        DurationSeconds = durationSeconds;
        HistoricalText = historicalText;
        Description = description;
    }

    public int Sequence { get; }
    public string Action { get; }
    public ulong? ModeratorId { get; }
    public DateTimeOffset? Timestamp { get; }
    public long? DurationSeconds { get; }
    public string? HistoricalText { get; }
    public string? Description { get; }
}