using System.ComponentModel.DataAnnotations.Schema;
using static System.StringComparison;

namespace SylvanBot.Application.Features.Tickets;

public sealed class Ticket
{
    public const int CommentLimit = 3000;

    public long Id { get; private set; }

    public ulong GuildId { get; init; }

    public long Number { get; init; }

    public TicketAction Action { get; init; }

    public ulong SubjectUserId { get; init; }

    public ulong ModeratorUserId { get; init; }

    public DateTimeOffset CreatedAtUtc { get; init; }

    public string Comment { get; private set; } = string.Empty;

    public long? DurationSeconds { get; private set; }

    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    public DateTimeOffset? AppliedTimeoutUntilUtc { get; private set; }

    public DateTimeOffset? TimeoutCheckAtUtc { get; set; }

    public string Status { get; private set; } = TicketStatus.Active;

    [NotMapped]
    public bool IsActiveTimeout => Action == TicketAction.Timeout && Status == TicketStatus.Active;

    [NotMapped]
    public bool IsActiveBan => Action == TicketAction.Ban && Status == TicketStatus.Active;

    public bool Hidden { get; private set; }

    public bool ReminderExempt { get; init; }

    public ulong? ApprovedByUserId { get; private set; }

    public DateTimeOffset? ApprovedAtUtc { get; private set; }

    [NotMapped]
    public bool IsApproved => Status == TicketStatus.Reverted || ApprovedAtUtc is not null;

    public ulong? SourceAuditId { get; init; }

    public ulong? LastAuditId { get; set; }

    public string AuditReason { get; init; } = string.Empty;

    public ulong? RoleId { get; init; }

    public bool ExpirySuspended { get; set; }

    public int Version { get; private set; }

    public TicketOperation? Pending { get; set; }

    public bool SendUncertain { get; set; }

    public DateTimeOffset? InitialPromptAfterUtc { get; set; }

    [NotMapped]
    public bool InitialPromptPending => InitialPromptAfterUtc is not null;

    public IList<TicketPublication> Publications { get; } = [];

    public IList<TicketHistoryEntry> ModificationHistory { get; } = [];

    [NotMapped]
    public bool Complete => !string.IsNullOrWhiteSpace(Comment)
                            && (Action != TicketAction.Timeout
                                || (DurationSeconds is > 0 && ExpiresAtUtc is not null));

    public static DateTimeOffset NativeTimeoutExpiry(DateTimeOffset expiry, DateTimeOffset now)
    {
        DateTimeOffset limit = now.AddDays(28).AddMinutes(-1);
        DateTimeOffset target = expiry < limit ? expiry : limit;

        // Discord's returned timestamps have millisecond precision; recovery compares exactly.
        return DateTimeOffset.FromUnixTimeMilliseconds(target.ToUnixTimeMilliseconds());
    }

    public static void ValidateComment(string comment)
    {
        if (string.IsNullOrWhiteSpace(comment) || comment.Length > CommentLimit)
            throw new BotCommandException($"Comments must contain 1 to {CommentLimit} characters.");
    }

    public bool CanCorrect(TicketActor actor) => actor.GuildId == GuildId
                                                 && actor.UserId != 0
                                                 && (actor.IsAdministrator
                                                     || actor.CanViewAuditLog
                                                     || (actor.UserId == ModeratorUserId && actor.CanApply(Action)));

    public void RequireEdit(TicketActor actor, int version)
    {
        if (!CanCorrect(actor))
            throw new BotCommandException("You do not have permission to edit this ticket.");

        if (Version != version)
            throw new BotCommandException("This ticket changed. Reopen it before saving.");

        if (Pending is not null)
            throw new BotCommandException("Resolve the pending Discord operation before editing details.");
    }

    public string ValidateEdit(TicketDetails details)
    {
        if (details.Duration.Value is null)
            throw new BotCommandException("A duration edit choice is required.");

        var comment = details.Comment ?? Comment;

        if (details.Comment is not null)
            ValidateComment(comment);

        if (!details.HasDuration)
            return comment;

        if (Action is not (TicketAction.Ban or TicketAction.Timeout or TicketAction.VoiceMute or TicketAction.VoiceDeafen or TicketAction.Role))
            throw new BotCommandException("This ticket type does not accept a duration.");

        _ = Action == TicketAction.Timeout
            ? details.TimeoutExpiry(CreatedAtUtc)
            : details.Expiry(CreatedAtUtc);

        return comment;
    }

    public void AppendComment(string addition, ulong moderatorId)
    {
        ValidateComment(addition);
        var comment = Comment.Length == 0 ? addition : Comment + "\n" + addition;
        ValidateComment(comment);
        Comment = comment;
        AppendHistory(TicketHistoryAction.AppendedComment, moderatorId);
    }

    public void SetComment(string comment, ulong moderatorId)
    {
        ValidateComment(comment);

        if (string.Equals(Comment, comment, Ordinal))
            return;

        Comment = comment;
        AppendHistory(TicketHistoryAction.SetComment, moderatorId);
    }

    public void SetDuration(
        long? seconds,
        ulong? moderatorId,
        DateTimeOffset? observedExpiry = null,
        bool canReview = false,
        bool requiresApproval = false)
    {
        DateTimeOffset? expiry = observedExpiry ?? (seconds is { } finite ? CreatedAtUtc.AddSeconds(finite) : null);

        if (DurationSeconds == seconds && ExpiresAtUtc == expiry && !ExpirySuspended)
            return;

        var durationChanged = DurationSeconds != seconds || ExpiresAtUtc != expiry;

        var needsReview = !string.Equals(Status, TicketStatus.Reverted, Ordinal)
                          && durationChanged
                          && (requiresApproval || (moderatorId is not null && !canReview));

        if (needsReview)
        {
            ApprovedAtUtc = null;
            ApprovedByUserId = null;
        }

        DurationSeconds = seconds;
        ExpiresAtUtc = expiry;
        ExpirySuspended = false;

        if (moderatorId is > 0)
            AppendHistory(TicketHistoryAction.SetDuration, moderatorId.Value, durationSeconds: seconds ?? long.MaxValue);
        else
            AdvanceVersion();
    }

    public void RequireVisibilityChange(TicketActor actor, int version)
    {
        var senior = actor.IsAdministrator || actor.CanViewAuditLog;

        if (!CanCorrect(actor) || (Action != TicketAction.Note && !senior) || (Hidden && !senior))
            throw new BotCommandException("You cannot change this ticket's visibility.");

        if (version != Version)
            throw new BotCommandException("This ticket changed. Refresh it before changing visibility.");
    }

    public void SetHidden(TicketActor actor, int version, bool hidden)
    {
        RequireVisibilityChange(actor, version);

        var restrictionUnresolved = Action is not (TicketAction.Note or TicketAction.Kick)
                                    && (Status == TicketStatus.Active || Pending is not null);

        if (hidden && restrictionUnresolved)
            throw new BotCommandException("Lift the restriction and resolve pending changes before hiding this ticket.");

        if (Hidden == hidden)
            return;

        Hidden = hidden;

        AppendHistory(hidden ? TicketHistoryAction.Hidden : TicketHistoryAction.Unhidden, actor.UserId);
    }

    public void AcceptCreation(bool canReview, bool requiresApproval = false)
    {
        if (!canReview || requiresApproval || Action == TicketAction.Note)
            return;

        ApprovedAtUtc = CreatedAtUtc;
        ApprovedByUserId = ModeratorUserId;
    }

    public void Approve(TicketActor actor, int version)
    {
        if (actor.GuildId != GuildId || actor.UserId == 0 || actor is { IsAdministrator: false, CanViewAuditLog: false })
            throw new BotCommandException("Approval requires Administrator or View Audit Log.");

        if (version != Version)
            throw new BotCommandException("This ticket changed. Reopen it before approving.");

        if (Hidden)
            throw new BotCommandException("Restore this hidden ticket before approving it.");

        if (Status == TicketStatus.Reverted)
            return;

        if (string.IsNullOrWhiteSpace(Comment))
            throw new BotCommandException("Add a comment using Edit before approving this ticket.");

        if (!Complete)
            throw new BotCommandException("Set a finite timeout duration using Edit before approving this ticket.");

        if (Pending is not null)
            throw new BotCommandException("A Discord change is awaiting confirmation. Refresh after reconciliation before approving.");

        if (IsApproved)
            return;

        ApprovedByUserId = actor.UserId;
        ApprovedAtUtc = DateTimeOffset.UtcNow;
        AppendHistory(TicketHistoryAction.Approved, actor.UserId);

        foreach (TicketPublication copy in Publications.Where(copy => copy.Current && !copy.Removed))
            copy.ApprovalReactionCleanupPending = true;
    }

    public bool TryApproveReaction(TicketActor actor, ulong channelId, ulong messageId)
    {
        if (IsApproved || Hidden)
            return false;

        TicketPublication? publication = Publications
            .FirstOrDefault(reference
                => reference.Current && !reference.Removed && reference.ChannelId == channelId && reference.MessageId == messageId);

        if (publication is null)
            return false;

        Approve(actor, publication.Revision);
        return true;
    }

    public void CompleteStaffReversal(ulong moderatorId, DateTimeOffset timestamp)
    {
        ArgumentOutOfRangeException.ThrowIfZero(moderatorId);

        if (Status != TicketStatus.Active)
            return;

        Status = TicketStatus.Reverted;
        AppendHistory(TicketHistoryAction.StaffReverted, moderatorId, timestamp);
    }

    public void End(string status)
    {
        if (Status == status)
            return;

        Status = status;

        AdvanceVersion();
    }

    public void AdvanceVersion() => Version++;

    public void BeginTimeoutChange(TicketOperation operation)
    {
        if (Action != TicketAction.Timeout || Pending is not null || operation.Kind != TicketOperationKind.SetTimeoutExpiry)
            throw new BotCommandException("This ticket cannot accept that pending change.");

        Pending = operation;
        Version++;
    }

    public bool NeedsTimeoutRenewal(DateTimeOffset now) => IsActiveTimeout
                                                           && !ExpirySuspended
                                                           && ExpiresAtUtc > now
                                                           && (AppliedTimeoutUntilUtc is null
                                                               || (AppliedTimeoutUntilUtc < ExpiresAtUtc
                                                                   && AppliedTimeoutUntilUtc <= now.AddDays(7)));

    public void ObserveTimeoutWindow(DateTimeOffset? expiry, DateTimeOffset now)
    {
        AppliedTimeoutUntilUtc = expiry;
        TimeoutCheckAtUtc = ExpiresAtUtc < now.AddDays(1) ? ExpiresAtUtc : now.AddDays(1);
    }

    public void ConfirmTimeoutChange(DateTimeOffset now, bool canReview = false)
    {
        TicketOperation pending = Pending ?? throw new InvalidOperationException("No timeout change is pending.");

        if (pending.Kind != TicketOperationKind.SetTimeoutExpiry || pending.ExpiryUtc is null)
            throw new InvalidOperationException("The pending operation is not a timeout change.");

        SetDuration(
            Math.Max(1, (long)Math.Ceiling((pending.ExpiryUtc.Value - CreatedAtUtc).TotalSeconds)),
            pending.RequestedBy,
            pending.ExpiryUtc.Value,
            canReview);

        ObserveTimeoutWindow(pending.NativeExpiryUtc ?? pending.ExpiryUtc.Value, now);

        if (pending.ExpiryUtc.Value <= now)
            End(TicketStatus.Expired);

        Pending = null;
    }

    public void Initialise(string comment, long? seconds, DateTimeOffset? expiry = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(GuildId);
        ArgumentOutOfRangeException.ThrowIfZero(SubjectUserId);
        ArgumentOutOfRangeException.ThrowIfZero(ModeratorUserId);

        if (comment.Length > CommentLimit)
            throw new BotCommandException("The comment is too long.");

        InitialPromptAfterUtc = SourceAuditId is not null && !ReminderExempt ? CreatedAtUtc : null;

        Comment = comment;
        DurationSeconds = seconds;
        ExpiresAtUtc = expiry ?? (seconds is { } finite ? CreatedAtUtc.AddSeconds(finite) : null);

        Status = Action switch
        {
            TicketAction.Note => TicketStatus.NotApplicable,
            TicketAction.Kick => TicketStatus.Applied,
            _ => TicketStatus.Active,
        };

        if (Action == TicketAction.Timeout && ExpiresAtUtc is { } timeoutExpiry)
            ObserveTimeoutWindow(timeoutExpiry, CreatedAtUtc);
    }

    private void AppendHistory(string action, ulong moderatorId, DateTimeOffset? timestamp = null, long? durationSeconds = null)
    {
        AdvanceVersion();

        ModificationHistory.Add(
            new TicketHistoryEntry(
                ModificationHistory.Count + 1,
                action,
                moderatorId,
                timestamp ?? DateTimeOffset.UtcNow,
                durationSeconds));
    }
}