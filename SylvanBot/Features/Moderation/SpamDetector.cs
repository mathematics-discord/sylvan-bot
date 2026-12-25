// ReSharper disable SuggestVarOrType_Elsewhere

namespace SylvanBot.Features.Moderation;

// Only the single Discord gateway dispatch loop supplies observations.
public sealed class SpamDetector(TimeProvider timeProvider)
{
    private readonly Dictionary<(ulong GuildId, ulong UserId), MemberBursts> _members = [];
    private DateTimeOffset _nextCleanup;

    public bool ObserveAttachments(ulong guildId, ulong userId, ulong channelId, DateTimeOffset postedAt, SpamDetectorOptions options)
    {
        MemberBursts member = GetMember(guildId, userId);
        return Observe(member, member.Channels, channelId, postedAt, options.Window, options.DistinctChannelThreshold);
    }

    public bool ObserveEdit(ulong guildId, ulong userId, ulong messageId, DateTimeOffset editedAt, SpamDetectorOptions options)
    {
        MemberBursts member = GetMember(guildId, userId);
        return Observe(member, member.EditedMessages, messageId, editedAt, options.EditWindowSeconds, options.EditedMessageCount);
    }

    private MemberBursts GetMember(ulong guildId, ulong userId)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();

        if (now >= _nextCleanup)
        {
            foreach (KeyValuePair<(ulong GuildId, ulong UserId), MemberBursts> entry in _members.Where(entry => entry.Value.ExpiresAt < now))
                _members.Remove(entry.Key);

            _nextCleanup = now.AddMinutes(1);
        }

        if (!_members.TryGetValue((guildId, userId), out MemberBursts? member))
            _members[(guildId, userId)] = member = new MemberBursts();

        return member;
    }

    private bool Observe(
        MemberBursts member,
        Dictionary<ulong, DateTimeOffset> observations,
        ulong id,
        DateTimeOffset timestamp,
        int windowSeconds,
        int threshold)
    {
        if (observations.TryGetValue(id, out DateTimeOffset previous) && previous >= timestamp)
            return false;

        observations[id] = timestamp;
        DateTimeOffset cutoff = observations.Values.Max().AddSeconds(-windowSeconds);

        foreach (KeyValuePair<ulong, DateTimeOffset> entry in observations.Where(entry => entry.Value < cutoff))
            observations.Remove(entry.Key);

        DateTimeOffset expiresAt = timeProvider.GetUtcNow().AddSeconds(windowSeconds);

        if (expiresAt > member.ExpiresAt)
            member.ExpiresAt = expiresAt;

        return timestamp >= cutoff && observations.Count >= threshold;
    }

    private sealed class MemberBursts
    {
        public Dictionary<ulong, DateTimeOffset> Channels { get; } = [];
        public Dictionary<ulong, DateTimeOffset> EditedMessages { get; } = [];
        public DateTimeOffset ExpiresAt { get; set; }
    }
}