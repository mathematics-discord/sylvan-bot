namespace SylvanBot.Application.Features.Tickets;

public sealed record ModerationAuditChange
{
    public required ulong GuildId { get; init; }
    public required ulong AuditId { get; init; }
    public required TicketAction Action { get; init; }
    public required ulong SubjectUserId { get; init; }
    public required ulong ModeratorUserId { get; init; }
    public required bool ModeratorIsBot { get; init; }
    public required string Reason { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }

    public ulong? RoleId { get; init; }
    public long? RestoredTicketNumber { get; init; }

    public DateTimeOffset? PreviousTimeout { get; init; }
    public bool Removed { get; init; }
    public bool RequiresApproval { get; init; }
    public Optional<DateTimeOffset> Timeout { get; init; } = Optional<DateTimeOffset>.None;
    public Optional<Guid> OperationId { get; init; } = Optional<Guid>.None;

    public bool CreatesTicket
        => !Removed
           && (Action != TicketAction.Timeout
               || (Timeout.TryGet(out DateTimeOffset current) && current > CreatedAtUtc && (PreviousTimeout is null || current > PreviousTimeout)));

    public bool ShowsRequestedChange(TicketOperation pending) => pending.Kind switch
    {
        TicketOperationKind.RemoveBan => Action == TicketAction.Ban && Removed,
        TicketOperationKind.RemoveRole => Action == TicketAction.Role && Removed,
        TicketOperationKind.SetTimeoutExpiry when Action == TicketAction.Timeout && pending.ExpiryUtc is { } expiry =>
            expiry <= CreatedAtUtc
                ? Removed
                : !Removed && Timeout.TryGet(out DateTimeOffset applied) && applied == (pending.NativeExpiryUtc ?? expiry),
        _ => false,
    };
}