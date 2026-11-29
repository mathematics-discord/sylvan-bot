using Discord.Rest;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SylvanBot.Application.Features.RolePersistence;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Features.Automod;

namespace SylvanBot.Features.Tickets;

// ReSharper disable once ClassNeverInstantiated.Global
public sealed partial class TicketCoordinator(
    IDbContextFactory<BotDbContext> contexts,
    DiscordSocketClient client,
    TicketExpiry expiry,
    TicketTimeoutEnforcement timeouts,
    TicketBoundary boundary,
    TicketReviewSummary reviewSummary,
    AutomodRuntime automod,
    ILogger logger)
{
    public async Task<string> CreateAsync(TicketActor actor, ulong subject, string comment, CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);
        await PrepareNoteAsync(db, actor, subject, token);
        Ticket.ValidateComment(comment);

        Ticket ticket = new Ticket
        {
            GuildId = actor.GuildId,
            SubjectUserId = subject,
            ModeratorUserId = actor.UserId,
            Action = TicketAction.Note,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

        ticket.Initialise(comment, null);
        db.Tickets.Add(ticket);
        await SaveAsync(db, token, "Saving the note could not be confirmed. Check the user's tickets before creating another note.");

        return Queued($"Saved ticket #{ticket.Number}.", changed: true);
    }

    public async Task PrepareNoteAsync(TicketActor actor, ulong subject, CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);
        await PrepareNoteAsync(db, actor, subject, token);
    }

    public async Task<(Ticket Ticket, string Response)> EditAsync(
        TicketActor actor,
        long number,
        int? version,
        TicketDetails details,
        CancellationToken ct,
        bool? hidden = null)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        Ticket ticket = await FindAsync(db, actor, number, ct);

        if (hidden.HasValue && ticket.Action != TicketAction.Note)
            throw new BotCommandException("Change visibility separately from ticket details.");

        var originalVersion = ticket.Version;
        ticket.RequireEdit(actor, version ?? originalVersion);
        var comment = ticket.ValidateEdit(details);
        var outcome = string.Empty;

        // Editors also submit the prefilled duration when only the comment changed.
        if (details.ChangesStoredDuration(ticket.DurationSeconds))
        {
            if (ticket.Action == TicketAction.Timeout)
                outcome = await timeouts.EditAsync(db, ticket, actor, details, ct);
            else
                ticket.SetDuration(details.DurationSeconds, actor.UserId, canReview: actor.IsAdministrator || actor.CanViewAuditLog);
        }

        if (hidden is { } noteVisibility)
            ticket.SetHidden(actor, originalVersion, noteVisibility);

        if (details.Comment is not null || hidden.HasValue)
            ticket.SetComment(comment, actor.UserId);

        await SaveAsync(db, ct);
        return (ticket, EditResponse(ticket, originalVersion, outcome));
    }

    public async Task<string> AppendAsync(TicketActor actor, long number, string comment, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        Ticket ticket = await FindAsync(db, actor, number, ct);
        ticket.RequireEdit(actor, ticket.Version);
        ticket.AppendComment(comment, actor.UserId);
        await SaveAsync(db, ct);
        return Queued($"Saved ticket #{number}.", changed: true);
    }

    public async Task<string> SetVisibilityAsync(TicketActor actor, TicketReference reference, int? version, bool hidden, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        Ticket ticket = await FindAsync(db, actor, reference, ct);
        var originalVersion = ticket.Version;
        var expectedVersion = version ?? originalVersion;

        if (hidden && ticket.Status == TicketStatus.Active)
        {
            ticket.RequireVisibilityChange(actor, expectedVersion);
            await RevertAsync(db, actor, ticket, expectedVersion, ct);
            ticket.SetHidden(actor, ticket.Version, true);

            await SaveAsync(db, ct, $"Ticket #{ticket.Number} was reverted. Hiding it could not be confirmed. Check its visibility.");
            return Queued($"Reverted the restriction and hid ticket #{ticket.Number}.", changed: true);
        }

        ticket.SetHidden(actor, expectedVersion, hidden);
        await SaveAsync(db, ct);
        return EditResponse(ticket, originalVersion);
    }

    public async Task<string> RevertAsync(TicketActor actor, TicketReference reference, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        Ticket ticket = await FindAsync(db, actor, reference, ct);
        return await RevertAsync(db, actor, ticket, ticket.Version, ct);
    }

    public async Task<string> ApproveMessageAsync(TicketActor actor, TicketMessage message, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        Ticket ticket = await FindAsync(db, actor, message, ct);

        TicketPublication copy = ticket.Publications
            .Single(copy => copy.ChannelId == message.ChannelId && copy.MessageId == message.MessageId);

        if (!copy.Current || copy.Removed)
            throw new BotCommandException("Open the current ticket message before approving.");

        return await ApproveAsync(db, ticket, actor, copy.Revision, ct);
    }

    public async Task<(Ticket Ticket, string Response)> ApproveAsync(TicketActor actor, long number, int version, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        Ticket ticket = await FindAsync(db, actor, number, ct);
        return (ticket, await ApproveAsync(db, ticket, actor, version, ct));
    }

    public async Task<Ticket?> ShowAsync(TicketActor actor, TicketReference reference, bool hidden, CancellationToken ct)
    {
        RequireStaff(actor, hidden);
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await EnabledAsync(db, actor.GuildId, ct);

        return await reference.InGuild(db, actor.GuildId)
            .AsNoTracking()
            .SingleOrDefaultAsync(ticket => ticket.Hidden == hidden, ct);
    }

    public async Task<Ticket> PrepareEditAsync(TicketActor actor, long number, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        Ticket ticket = await FindAsync(db, actor, number, ct);
        ticket.RequireEdit(actor, ticket.Version);

        return ticket;
    }

    public async Task<(Ticket? Ticket, int Ready, int Waiting)> ReviewQueueAsync(TicketActor actor, long after, CancellationToken ct)
    {
        RequireStaff(actor, hidden: true);
        using OperationTiming timing = new OperationTiming(logger.ForContext("GuildId", actor.GuildId), "ticket.review_queue", "configuration");
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await EnabledAsync(db, actor.GuildId, ct);

        IQueryable<Ticket> pending = AwaitingApproval(db.Tickets, actor.GuildId);

        // Match Complete's Unicode whitespace semantics; the provider's
        // IsNullOrWhiteSpace translation recognises only a subset of these characters.
        const string whitespace =
            "\t\n\v\f\r\u0020\u0085\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000";

        var eligibility = pending
            .Select(ticket => new
            {
                Ticket = ticket,
                Ready = ticket.Comment != null
                        && ticket.Comment.Trim(whitespace.ToCharArray()) != string.Empty
                        && (ticket.Action != TicketAction.Timeout
                            || (ticket.DurationSeconds > 0 && ticket.ExpiresAtUtc != null))
                        && ticket.Pending == null,
            });

        timing.Next("counting");

        Dictionary<bool, int> counts = await eligibility
            .GroupBy(ticket => ticket.Ready)
            .Select(group => new { Ready = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Ready, group => group.Count, ct);

        var ready = counts.GetValueOrDefault(true);
        var waiting = counts.GetValueOrDefault(false);

        timing.Next("next_ticket");

        Ticket? next = await eligibility
            .Where(ticket => ticket.Ready && ticket.Ticket.Number > after)
            .Select(ticket => ticket.Ticket)
            .AsNoTracking()
            .OrderBy(ticket => ticket.Number)
            .FirstOrDefaultAsync(ct);

        logger.Debug("Ticket review queue in guild {GuildId}: {ReadyCount} ready, {WaitingCount} waiting", actor.GuildId, ready, waiting);

        return (next, ready, waiting);
    }

    public async Task<TicketConfiguration> GetConfigurationAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.TicketConfigurations
                   .AsNoTracking()
                   .SingleOrDefaultAsync(config => config.GuildId == guildId, ct)
               ?? new TicketConfiguration { GuildId = guildId };
    }

    public async Task<TicketConfiguration> ConfigureAsync(
        ulong guildId,
        bool? enabled,
        ulong? channelId,
        int? reminderIntervalSeconds,
        CancellationToken ct,
        ulong? trackedRoleAdd = null,
        ulong? trackedRoleRemove = null)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        TicketConfiguration? config = await db.TicketConfigurations
            .SingleOrDefaultAsync(value => value.GuildId == guildId, ct);

        if (config is null)
        {
            config = new TicketConfiguration { GuildId = guildId };
            db.TicketConfigurations.Add(config);
        }

        var destination = channelId ?? config.DestinationChannelId;

        if (reminderIntervalSeconds < 60 || ((enabled ?? config.Enabled) && destination is null))
            throw new BotCommandException("Choose a tickets channel and a reminder interval of at least one minute.");

        if (enabled == true)
            await boundary.CheckCaptureAsync(guildId, ct);

        if (enabled == true && (!config.Enabled || config.CaptureFromUtc is null))
            config.CaptureFromUtc = DateTimeOffset.UtcNow;

        var resetReminders = enabled is { } active && active != config.Enabled;

        config.Enabled = enabled ?? config.Enabled;
        config.DestinationChannelId = destination;
        config.ReminderIntervalSeconds = reminderIntervalSeconds ?? config.ReminderIntervalSeconds;

        if (trackedRoleAdd is { } added && !config.TrackedRoleIds.Contains(checked((long)added)))
            config.TrackedRoleIds.Add(checked((long)added));

        if (trackedRoleRemove is { } removed)
            config.TrackedRoleIds.Remove(checked((long)removed));

        if (enabled is not null)
            automod.CloseGuild(guildId);

        await SaveAsync(db, ct);
        reviewSummary.MarkDirty(guildId);

        if (enabled is null)
            return config;

        if (!await automod.RefreshAsync(guildId, ct))

            throw new BotCommandException(
                "Settings saved, but the shared ticket/Automod gate remains closed. Retry /config tickets enabled with the intended state.");


        automod.OpenGuild(guildId);

        if (!resetReminders)
            return config;

        IQueryable<Ticket> dbTickets = db.Tickets;

        await db.TicketModerators
            .Where(moderator => dbTickets.Any(ticket => ticket.GuildId == guildId && ticket.Id == moderator.ActiveTicketId))
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(moderator => moderator.NextDeliveryUtc, (DateTimeOffset?)null)
                    .SetProperty(moderator => moderator.Version, moderator => moderator.Version + 1),
                ct);

        return config;
    }

    internal static IQueryable<Ticket> AwaitingApproval(IQueryable<Ticket> tickets, ulong guildId) =>
        tickets.Where(ticket => ticket.GuildId == guildId
                                && !ticket.Hidden
                                && ticket.ApprovedAtUtc == null
                                && ticket.Status != TicketStatus.Reverted
                                && ticket.Action != TicketAction.Note);

    internal static async Task<TicketConfiguration> EnabledAsync(BotDbContext db, ulong guildId, CancellationToken token)
    {
        TicketConfiguration? config = await db.TicketConfigurations.SingleOrDefaultAsync(value => value.GuildId == guildId, token);

        return config is { Enabled: true, DestinationChannelId: not null }
            ? config
            : throw new BotCommandException("Tickets are not enabled in this server.");
    }

    internal static void RequireStaff(TicketActor actor, bool hidden)
    {
        var staff = actor.IsAdministrator
                    || actor.CanViewAuditLog
                    || actor.CanTimeoutMembers
                    || actor.CanBanMembers
                    || actor.CanKickMembers
                    || actor.CanMuteMembers
                    || actor.CanDeafenMembers
                    || actor.CanManageRoles;

        if (actor.UserId == 0 || actor.GuildId == 0 || !staff || (hidden && actor is { IsAdministrator: false, CanViewAuditLog: false }))
            throw new BotCommandException("Staff access is required; hidden tickets require View Audit Log or Administrator.");
    }

    internal async Task<(List<Ticket> Items, bool HasMore)> ListAsync(TicketActor actor, ulong subject, int page, bool hidden, CancellationToken ct)
    {
        if (subject == 0 || page is < 1 or > 1_000_000)
            throw new BotCommandException("Supply a valid user and a page between 1 and 1,000,000.");

        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        await EnabledAsync(db, actor.GuildId, ct);
        RequireStaff(actor, hidden);
        var senior = actor.IsAdministrator || actor.CanViewAuditLog;

        List<Ticket> tickets = await db.Tickets
            .AsNoTracking()
            .Where(ticket => ticket.GuildId == actor.GuildId
                             && ticket.SubjectUserId == subject
                             && (!hidden || ticket.Hidden)
                             && (senior || !ticket.Hidden))
            .OrderByDescending(ticket => ticket.CreatedAtUtc)
            .ThenByDescending(ticket => ticket.Id)
            .Skip((page - 1) * 10)
            .Take(11)
            .ToListAsync(ct);

        var hasMore = tickets.Count > 10;

        if (hasMore)
            tickets.RemoveAt(10);

        return (tickets, hasMore);
    }

    internal async Task<bool> AcceptScanAsync(
        TicketConfiguration scannedConfig,
        ImmutableArray<ModerationAuditChange> observations,
        DateTimeOffset started,
        CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);
        TicketConfiguration config = await db.TicketConfigurations.SingleAsync(value => value.GuildId == scannedConfig.GuildId, token);

        if (config.CaptureFromUtc != scannedConfig.CaptureFromUtc)
            return false;

        Dictionary<ulong, bool> reviewPermissions = [];

        async Task<bool> ResolveReviewPermissionAsync(ulong userId)
        {
            if (reviewPermissions.TryGetValue(userId, out var cached))
                return cached;

            var allowed = await boundary.CanReviewAsync(config.GuildId, userId, token);
            reviewPermissions.Add(userId, allowed);
            return allowed;
        }

        Dictionary<Guid, ulong> correlations = [];

        foreach (ModerationAuditChange value in observations)

            if (value.OperationId.TryGet(out Guid correlation))
                correlations[correlation] = Math.Max(correlations.GetValueOrDefault(correlation), value.AuditId);


        IEnumerable<IGrouping<ulong, ModerationAuditChange>> groups = observations
            .GroupBy(observation => observation.AuditId);

        foreach (IGrouping<ulong, ModerationAuditChange> group in groups)
        {
            await using (IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token))
            {
                foreach (ModerationAuditChange observation in group)
                    await RecordAuditAsync(
                        db,
                        config,
                        observation,
                        correlations,
                        automod.IsEnabled(config.GuildId),
                        ResolveReviewPermissionAsync,
                        token);

                await transaction.CommitAsync(token);
            }

            db.ChangeTracker.Clear();
            db.Attach(config);
        }

        config.LastAuditScanAtUtc = started;
        await db.SaveChangesAsync(token);
        return true;
    }

    internal async Task RecoverAsync(ulong guildId, long id, bool auditCurrent, CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);
        TicketConfiguration config = await db.TicketConfigurations.SingleAsync(value => value.GuildId == guildId, token);
        auditCurrent = auditCurrent && config.LastAuditScanAtUtc >= config.CaptureFromUtc;

        Ticket ticket = await db.Tickets
            .SingleAsync(value => value.GuildId == guildId && value.Id == id, token);

        DateTimeOffset? lastScan = auditCurrent ? config.LastAuditScanAtUtc : null;

        if (ticket.Action == TicketAction.Timeout)
            await timeouts.ReconcileAsync(db, ticket, auditCurrent, token);
        else if (ticket.Action is TicketAction.Ban or TicketAction.Role)
            await expiry.ReconcileAsync(db, ticket, lastScan, token);

        await db.SaveChangesAsync(token);
    }

    internal async Task ScheduleTimeoutChecksAsync(ulong guildId, ulong userId, CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);

        IQueryable<Ticket> tickets = db.Tickets
            .Where(ticket => ticket.GuildId == guildId
                             && (userId == 0 || ticket.SubjectUserId == userId)
                             && ticket.Action == TicketAction.Timeout
                             && ticket.Status == TicketStatus.Active);

        await tickets
            .ExecuteUpdateAsync(update => update.SetProperty(ticket => ticket.TimeoutCheckAtUtc, DateTimeOffset.UtcNow), token);
    }

    internal async Task SuspendRestrictionsAsync(ulong guildId, CancellationToken token)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(token);

        IQueryable<Ticket> tickets = db.Tickets
            .Where(ticket => ticket.GuildId == guildId
                             && !ticket.ExpirySuspended
                             && ticket.Status == TicketStatus.Active
                             && (ticket.Action == TicketAction.Ban || ticket.Action == TicketAction.Timeout || ticket.Action == TicketAction.Role));

        await tickets
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(ticket => ticket.ExpirySuspended, true)
                    .SetProperty(ticket => ticket.Version, ticket => ticket.Action == TicketAction.Timeout ? ticket.Version + 1 : ticket.Version),
                token);
    }

    private static string EditResponse(Ticket ticket, int originalVersion, string outcome = "")
    {
        var changed = ticket.Version != originalVersion;
        var message = changed ? $"Saved ticket #{ticket.Number}." : $"Ticket #{ticket.Number}: nothing changed.";
        return Queued(outcome.Length == 0 ? message : message + "\n" + outcome, changed);
    }

    private static string Queued(string response, bool changed) => changed
        ? response + "\nChannel updates are queued."
        : response;

    private static async Task PrepareNoteAsync(BotDbContext db, TicketActor actor, ulong subject, CancellationToken token)
    {
        if (subject == 0 || actor.UserId == 0 || actor is { IsAdministrator: false, CanViewAuditLog: false, CanTimeoutMembers: false })
            throw new BotCommandException("Creating notes requires Moderate Members or Administrator and a valid subject.");

        await EnabledAsync(db, actor.GuildId, token);
    }

    private static async Task<Ticket> FindAsync(BotDbContext db, TicketActor actor, TicketReference reference, CancellationToken token)
    {
        if (reference.Value is long and <= 0)
            throw new BotCommandException("Supply a positive ticket number.");

        IQueryable<Ticket> tickets = reference.InGuild(db, actor.GuildId);

        if (reference.Value is TicketMessage)
            tickets = tickets.Where(ticket => !ticket.Hidden);

        Ticket ticket = await tickets.SingleOrDefaultAsync(token)
                        ?? throw new BotCommandException("No matching ticket in this server.");

        RequireStaff(actor, ticket.Hidden);
        await EnabledAsync(db, actor.GuildId, token);

        return ticket;
    }

    private async Task<string> ApproveAsync(BotDbContext db, Ticket ticket, TicketActor actor, int version, CancellationToken ct)
    {
        ticket.Approve(actor, version);

        if (ticket.Version == version)
            return $"Ticket #{ticket.Number} is already approved.";

        await SaveAsync(db, ct);
        return Queued($"Approved ticket #{ticket.Number}.", changed: true);
    }

    private async Task<string> RevertAsync(BotDbContext db, TicketActor actor, Ticket ticket, int version, CancellationToken ct)
    {
        ticket.RequireEdit(actor, version);

        if (ticket.Action is TicketAction.Note or TicketAction.Kick)
            throw new BotCommandException("Notes and kicks have no active restriction to revert.");

        if (ticket.Status != TicketStatus.Active)
            throw new BotCommandException("This ticket no longer has an active restriction.");

        if (!actor.CanApply(ticket.Action))
            throw new BotCommandException("You need the Discord permission for this restriction to revert it.");

        await RevertRestrictionAsync(db, actor, ticket, ct);
        ticket.CompleteStaffReversal(actor.UserId, DateTimeOffset.UtcNow);

        try
        {
            if (ticket.Action == TicketAction.Role)
            {
                PendingRole? savedRole = await db.PendingRoles.SingleOrDefaultAsync(
                    value => value.GuildId == actor.GuildId
                             && value.UserId == ticket.SubjectUserId
                             && value.RoleId == ticket.RoleId,
                    ct);

                if (savedRole is not null)
                    db.PendingRoles.Remove(savedRole);
            }

            await db.SaveChangesAsync(ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new BotCommandException(
                $"The reversal record for ticket #{ticket.Number} could not be confirmed. Check the live restriction and the ticket before retrying.",
                exception);
        }

        return Queued($"Reverted ticket #{ticket.Number}. The record is retained.", changed: true);
    }

    private async Task RevertRestrictionAsync(BotDbContext db, TicketActor actor, Ticket ticket, CancellationToken ct)
    {
        RequestOptions options = TicketBoundary.Options(ct);
        options.AuditLogReason = $"Revert Sylvan ticket {ticket.Number}; moderator {actor.UserId}";
        RestGuild guild = await client.Rest.GetGuildAsync(actor.GuildId, options);

        // Bans belong to a user ID; all other restrictions here belong to a member.
        IGuildUser? member = null;

        if (ticket.Action != TicketAction.Ban)
        {
            member = await guild.GetUserAsync(ticket.SubjectUserId, options);

            if (member is null)
                return;
        }

        if (ticket.SubjectUserId == actor.UserId || ticket.SubjectUserId == guild.OwnerId)
            throw new BotCommandException("You cannot revert a restriction on yourself or the server owner.");

        await RequireCurrentRestrictionAsync(db, actor, ticket, ct);

        if (member is not null)
        {
            IGuildUser moderator = await boundary.GetMemberAsync(actor.GuildId, actor.UserId, ct)
                                   ?? throw new BotCommandException("The responsible moderator is no longer available.");

            IGuildUser bot = (IGuildUser?)client.GetGuild(actor.GuildId)?.CurrentUser
                             ?? await guild.GetCurrentUserAsync(options);

            int HighestRole(IGuildUser user) => user.RoleIds
                .Select(id => guild.GetRole(id)?.Position ?? 0)
                .DefaultIfEmpty(0)
                .Max();

            var moderatorPosition = HighestRole(moderator);
            var botPosition = HighestRole(bot);
            var targetPosition = HighestRole(member);

            var hierarchyBlocked = (actor.UserId != guild.OwnerId && moderatorPosition <= targetPosition)
                                   || botPosition <= targetPosition;

            if (hierarchyBlocked)
                throw new BotCommandException("The member must be below both you and Sylvan in the role hierarchy.");

            var timeoutChanged = ticket.Action == TicketAction.Timeout
                                 && member.TimedOutUntil != ticket.AppliedTimeoutUntilUtc;

            if (timeoutChanged)
                throw new BotCommandException("The live timeout changed. Refresh after audit reconciliation.");

            if (ticket.Action == TicketAction.Role)
            {
                RestRole? role = guild.GetRole(ticket.RoleId!.Value);

                var cannotManageRole = role is null
                                       || role.IsManaged
                                       || role.Id == guild.Id
                                       || role.Position >= botPosition
                                       || (actor.UserId != guild.OwnerId && role.Position >= moderatorPosition);

                if (cannotManageRole)
                    throw new BotCommandException("You cannot manage this ticket's role.");
            }
        }

        try
        {
            switch (ticket.Action)
            {
                case TicketAction.Ban:
                    await guild.RemoveBanAsync(ticket.SubjectUserId, options);
                    break;
                case TicketAction.Timeout:
                    await member!.RemoveTimeOutAsync(options);
                    break;
                case TicketAction.Role:
                    await member!.RemoveRoleAsync(ticket.RoleId!.Value, options);
                    break;
                case TicketAction.VoiceMute:
                    await member!.ModifyAsync(properties => properties.Mute = false, options);
                    break;
                case TicketAction.VoiceDeafen:
                    await member!.ModifyAsync(properties => properties.Deaf = false, options);
                    break;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.Warning(
                exception,
                "Revert could not be confirmed for ticket {TicketId} in guild {GuildId}, action {Action}",
                ticket.Id,
                ticket.GuildId,
                ticket.Action);

            throw new BotCommandException(
                "Discord could not confirm the reversal. Check permissions, hierarchy, and member state, then refresh after audit reconciliation before retrying.",
                exception);
        }
    }

    private async Task RequireCurrentRestrictionAsync(BotDbContext db, TicketActor actor, Ticket ticket, CancellationToken ct)
    {
        TicketConfiguration config = await db.TicketConfigurations.FindAsync([actor.GuildId], ct)
                                     ?? throw new BotCommandException("Ticket configuration is unavailable.");

        DateTimeOffset? from = config.LastAuditScanAtUtc;

        if (ticket.SourceAuditId is null || from is null || from < DateTimeOffset.UtcNow.AddDays(-45))
            throw new BotCommandException("Refresh after audit reconciliation before reverting this restriction.");

        if (await TicketExpiry.HasNewerRestrictionAsync(db, ticket, ct))
            throw new BotCommandException("A newer ticket records this restriction. Check the current ticket before reverting.");

        ImmutableArray<ModerationAuditChange> observations = await boundary.ReadAuditAsync(actor.GuildId, from.Value.AddMinutes(-10), ct);

        var newer = observations.Any(value => value.Action == ticket.Action
                                              && value.SubjectUserId == ticket.SubjectUserId
                                              && value.RoleId == ticket.RoleId
                                              && value.AuditId > ticket.LastAuditId);

        if (newer)
            throw new BotCommandException("A newer change awaits audit reconciliation. Refresh before reverting.");
    }

    private async Task SaveAsync(BotDbContext db, CancellationToken token, string? failure = null)
    {
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateConcurrencyException exception) when (failure is null)
        {
            throw new BotCommandException("This record changed. Reopen it before saving.", exception);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.Error("Ticket save could not be confirmed ({FailureType})", exception.GetType().Name);
            throw new BotCommandException(failure ?? "Saving could not be confirmed. Read the saved ticket before retrying.", exception);
        }
    }
}