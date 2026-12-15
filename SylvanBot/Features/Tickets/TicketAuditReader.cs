using System.Globalization;
using System.Text.Json;
using SylvanBot.Application.Features.Tickets;
using static System.StringComparison;

namespace SylvanBot.Features.Tickets;

public static class TicketAuditReader
{
    public static ImmutableArray<ModerationAuditChange> Read(
        ulong guildId,
        JsonElement entry,
        IReadOnlySet<ulong> botIds,
        ulong ownBotId)
    {
        var auditId = RequiredId(entry, "id");
        ActionType action = (ActionType)entry.GetProperty("action_type").GetInt32();

        if (action is not (ActionType.Kick or ActionType.Ban or ActionType.Unban or ActionType.MemberUpdated or ActionType.MemberRoleUpdated))
            return [];

        var subjectId = RequiredId(entry, "target_id");
        var moderatorId = RequiredId(entry, "user_id");
        var reason = entry.TryGetProperty("reason", out JsonElement reasonValue) ? reasonValue.GetString() ?? string.Empty : string.Empty;
        var ownBot = moderatorId == ownBotId;
        var moderatorIsBot = ownBot || botIds.Contains(moderatorId);

        ModerationAuditChange CreateChange(TicketAction ticketAction, bool removed = false)
        {
            ModerationAuditChange result = new ModerationAuditChange
            {
                GuildId = guildId,
                AuditId = auditId,
                Action = ticketAction,
                Removed = removed,
                SubjectUserId = subjectId,
                ModeratorUserId = moderatorId,
                ModeratorIsBot = moderatorIsBot,
                Reason = reason,
                CreatedAtUtc = SnowflakeUtils.FromSnowflake(auditId),
            };

            return ownBot ? ReadSylvanDetails(result) : result;
        }

        switch (action)
        {
            case ActionType.Kick:
                return [CreateChange(TicketAction.Kick)];
            case ActionType.Ban:
                return [CreateChange(TicketAction.Ban)];
            case ActionType.Unban:
                return [CreateChange(TicketAction.Ban, removed: true)];
        }

        if (!entry.TryGetProperty("changes", out JsonElement changes))
            return [];

        ImmutableArray<ModerationAuditChange>.Builder observations = ImmutableArray.CreateBuilder<ModerationAuditChange>();

        foreach (JsonElement change in changes.EnumerateArray())
        {
            var key = change.GetProperty("key").GetString();

            switch (action)
            {
                case ActionType.MemberUpdated when string.Equals(key, "communication_disabled_until", Ordinal):
                    AddTimeoutChange(CreateChange(TicketAction.Timeout), change, observations);
                    break;
                case ActionType.MemberUpdated when key is "mute" or "deaf":
                    AddVoiceChange(CreateChange(key == "mute" ? TicketAction.VoiceMute : TicketAction.VoiceDeafen), change, observations);
                    break;
                case ActionType.MemberRoleUpdated when key is "$add" or "$remove":
                    AddRoleChanges(CreateChange(TicketAction.Role, removed: key == "$remove"), change, observations);
                    break;
            }
        }

        return observations.ToImmutable();
    }

    public static ulong RequiredId(JsonElement entry, string field)
    {
        var hasField = entry.TryGetProperty(field, out JsonElement value);
        var isString = hasField && value.ValueKind == JsonValueKind.String;
        ulong id = 0;

        var hasParsedId = isString && ulong.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out id);
        var hasValidId = hasParsedId && id != 0;

        return !hasValidId
            ? throw new InvalidDataException($"Audit entry has a missing or invalid {field}.")
            : id;
    }

    private static ModerationAuditChange ReadSylvanDetails(ModerationAuditChange observation)
    {
        var reason = observation.Reason;
        const string operationMarker = "; operation ";
        var marker = reason.LastIndexOf(operationMarker, Ordinal);
        var hasOperationMarker = marker >= 0;
        Guid parsedOperation = Guid.Empty;

        var hasOperationId = hasOperationMarker
                             && Guid.TryParseExact(reason[(marker + operationMarker.Length)..], "D", out parsedOperation);

        DotNext.Optional<Guid> operationId = DotNext.Optional<Guid>.None;

        if (hasOperationId)
            operationId = parsedOperation;

        const string restoration = "Role persistence; ticket ";
        var isRoleRestoration = reason.StartsWith(restoration, Ordinal);
        long restoredNumber = 0;

        var hasRestoredNumber = isRoleRestoration && long.TryParse(reason[restoration.Length..], out restoredNumber);
        var hasValidRestoredTicket = hasRestoredNumber && restoredNumber > 0;
        var isPatternMatch = reason.StartsWith("Automatic action: message matches pattern ", Ordinal);
        var isAutomodBan = reason.StartsWith("Automod ban rule ", Ordinal);

        return observation with
        {
            OperationId = operationId,
            RestoredTicketNumber = hasValidRestoredTicket ? restoredNumber : null,
            RequiresApproval = isPatternMatch || isAutomodBan,
        };
    }

    private static void AddTimeoutChange(
        ModerationAuditChange observation,
        JsonElement change,
        ImmutableArray<ModerationAuditChange>.Builder observations)
    {
        DateTimeOffset? previous = ReadTimestamp(change, "old_value");
        DateTimeOffset? expiry = ReadTimestamp(change, "new_value");

        if (previous == expiry)
            return;

        observations.Add(
            observation with
            {
                PreviousTimeout = previous,
                Removed = expiry is null || expiry <= observation.CreatedAtUtc,
                Timeout = expiry is { } newExpiry ? newExpiry : DotNext.Optional<DateTimeOffset>.None,
            });
    }

    private static void AddVoiceChange(
        ModerationAuditChange observation,
        JsonElement change,
        ImmutableArray<ModerationAuditChange>.Builder observations)
    {
        var hasOldValue = change.TryGetProperty("old_value", out JsonElement oldValue);
        var hasNewValue = change.TryGetProperty("new_value", out JsonElement newValue);
        var wasRestricted = hasOldValue && oldValue.ValueKind == JsonValueKind.True;
        var isRestricted = hasNewValue && newValue.ValueKind == JsonValueKind.True;

        if (wasRestricted == isRestricted)
            return;

        observations.Add(observation with { Removed = !isRestricted });
    }

    private static void AddRoleChanges(
        ModerationAuditChange observation,
        JsonElement change,
        ImmutableArray<ModerationAuditChange>.Builder observations)
    {
        if (!change.TryGetProperty("new_value", out JsonElement roles))
            return;

        IEnumerable<ModerationAuditChange> roleChanges = roles
            .EnumerateArray()
            .Select(role => observation with { RoleId = RequiredId(role, "id"), });

        observations.AddRange(roleChanges);
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement change, string field)
    {
        var hasField = change.TryGetProperty(field, out JsonElement value);
        var hasTimestamp = hasField && value.ValueKind != JsonValueKind.Null;

        if (!hasTimestamp)
            return null;

        return value.GetDateTimeOffset();
    }
}