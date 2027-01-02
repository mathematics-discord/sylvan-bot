using System.Globalization;
using System.Text.Json;
using SylvanBot.Application.Features.Tickets;
using static System.StringComparison;

namespace SylvanBot.Features.Tickets;

public sealed class TicketAuditReader
{
    private readonly HashSet<ulong> _botIds = [];
    private readonly HashSet<ulong> _excludedBotIds = [];

    public TicketAuditReader(JsonElement page, IReadOnlyCollection<string> excludedBotUsernames)
    {
        if (!page.TryGetProperty("users", out JsonElement users))
            return;

        foreach (JsonElement user in users.EnumerateArray())
        {
            if (!user.TryGetProperty("bot", out JsonElement bot) || bot.ValueKind != JsonValueKind.True)
                continue;

            ulong id = RequiredId(user, "id");
            _botIds.Add(id);

            bool excluded = user.TryGetProperty("username", out JsonElement username)
                && username.ValueKind == JsonValueKind.String
                && username.GetString() is { Length: > 0 } name
                && excludedBotUsernames.Contains(name, StringComparer.OrdinalIgnoreCase);

            if (excluded)
                _excludedBotIds.Add(id);
        }
    }

    public int ExcludedCount { get; private set; }

    public ImmutableArray<ModerationAuditChange> Read(ulong guildId, JsonElement entry, ulong ownBotId)
    {
        ulong auditId = RequiredId(entry, "id");
        ActionType action = (ActionType)entry.GetProperty("action_type").GetInt32();

        if (action is not (ActionType.Kick or ActionType.Ban or ActionType.Unban or ActionType.MemberUpdated or ActionType.MemberRoleUpdated))
            return [];

        ulong moderatorId = RequiredId(entry, "user_id");

        if (_excludedBotIds.Contains(moderatorId))
        {
            ExcludedCount++;
            return [];
        }

        ulong subjectId = RequiredId(entry, "target_id");
        string reason = entry.TryGetProperty("reason", out JsonElement reasonValue) ? reasonValue.GetString() ?? string.Empty : string.Empty;
        bool ownBot = moderatorId == ownBotId;
        bool moderatorIsBot = ownBot || _botIds.Contains(moderatorId);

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
            string? key = change.GetProperty("key").GetString();

            switch (action)
            {
                case ActionType.MemberUpdated when string.Equals(key, "communication_disabled_until", Ordinal):
                    AddTimeoutChange(CreateChange(TicketAction.Timeout), change, observations);
                    break;
                case ActionType.MemberUpdated when key is "mute" or "deaf":
                    AddVoiceChange(CreateChange(key == "mute" ? TicketAction.VoiceMute : TicketAction.VoiceDeafen), change, observations);
                    break;
                case ActionType.MemberRoleUpdated when key is "$add" or "$remove":
                    AddRoleChanges(CreateChange(TicketAction.Role, key == "$remove"), change, observations);
                    break;
            }
        }

        return observations.ToImmutable();
    }

    public static ulong RequiredId(JsonElement entry, string field)
    {
        bool hasField = entry.TryGetProperty(field, out JsonElement value);
        bool isString = hasField && value.ValueKind == JsonValueKind.String;
        ulong id = 0;

        bool hasParsedId = isString && ulong.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out id);
        bool hasValidId = hasParsedId && id != 0;

        return !hasValidId
            ? throw new InvalidDataException($"Audit entry has a missing or invalid {field}.")
            : id;
    }

    private static ModerationAuditChange ReadSylvanDetails(ModerationAuditChange observation)
    {
        string reason = observation.Reason;
        const string operationMarker = "; operation ";
        int marker = reason.LastIndexOf(operationMarker, Ordinal);
        bool hasOperationMarker = marker >= 0;
        Guid parsedOperation = Guid.Empty;

        bool hasOperationId = hasOperationMarker
            && Guid.TryParseExact(reason[(marker + operationMarker.Length)..], "D", out parsedOperation);

        DotNext.Optional<Guid> operationId = DotNext.Optional<Guid>.None;

        if (hasOperationId)
            operationId = parsedOperation;

        const string restoration = "Role persistence; ticket ";
        bool isRoleRestoration = reason.StartsWith(restoration, Ordinal);
        long restoredNumber = 0;

        bool hasRestoredNumber = isRoleRestoration && long.TryParse(reason[restoration.Length..], out restoredNumber);
        bool hasValidRestoredTicket = hasRestoredNumber && restoredNumber > 0;
        bool isPatternMatch = reason.StartsWith("Automatic action: message matches pattern ", Ordinal);
        bool isAutomodBan = reason.StartsWith("Automod ban rule ", Ordinal);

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
        bool hasOldValue = change.TryGetProperty("old_value", out JsonElement oldValue);
        bool hasNewValue = change.TryGetProperty("new_value", out JsonElement newValue);
        bool wasRestricted = hasOldValue && oldValue.ValueKind == JsonValueKind.True;
        bool isRestricted = hasNewValue && newValue.ValueKind == JsonValueKind.True;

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
            .Select(role => observation with { RoleId = RequiredId(role, "id") });

        observations.AddRange(roleChanges);
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement change, string field)
    {
        bool hasField = change.TryGetProperty(field, out JsonElement value);
        bool hasTimestamp = hasField && value.ValueKind != JsonValueKind.Null;

        if (!hasTimestamp)
            return null;

        return value.GetDateTimeOffset();
    }
}