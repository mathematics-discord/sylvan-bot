using System.Collections.Concurrent;
using Discord.Net;
using Discord.Rest;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabGame;

namespace SylvanBot.Features.Crabs;

public sealed partial class CrabPublisher
{
    private const string GazetteRole = "🦀";
    private const int BatchSize = 20;

    // Only a positive grant can add evidence directly. A removal always needs authoritative verification.
    private readonly ConcurrentDictionary<ulong, ulong> _roles = new ConcurrentDictionary<ulong, ulong>();

    private readonly ConcurrentDictionary<ulong, bool> _checkHolders = new ConcurrentDictionary<ulong, bool>();

    // Null means join or leave, zero means possible grant, and a role ID means removal of that generation.
    private readonly ConcurrentDictionary<(ulong Guild, ulong User), ulong?> _memberChanges =
        new ConcurrentDictionary<(ulong Guild, ulong User), ulong?>();

    private readonly ConcurrentDictionary<ulong, HashSet<ulong>> _subscribers = new ConcurrentDictionary<ulong, HashSet<ulong>>();
    private readonly Dictionary<ulong, DateTimeOffset> _circulationRetries = [];
    private readonly Dictionary<ulong, ulong> _lastRestored = [];

    internal static DotNext.Optional<ulong> TemporaryRole(IEnumerable<(ulong Id, string Name)> candidates, string temporary) =>
        candidates
            .Where(role => string.Equals(role.Name, temporary, StringComparison.Ordinal))
            .Select(role => new DotNext.Optional<ulong>(role.Id))
            .SingleOrDefault();

    internal static void CheckRole(SocketGuild guild, IRole role)
    {
        if (role.Guild.Id != guild.Id || role.Id == guild.Id || role.IsManaged || role.Permissions.RawValue != 0)
            throw new UnauthorizedAccessException("The Gazette role carries additional authority.");

        if (!string.Equals(role.Name, GazetteRole, StringComparison.Ordinal) && !role.Name.StartsWith("crab-gazette-", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Unexpected Gazette role name.");

        // Threads inherit overwrites from their parent channel. Discord.NET throws if asked for their own.
        bool hasOverwrite = guild.Channels
            .Where(channel => channel is not SocketThreadChannel)
            .SelectMany(channel => channel.PermissionOverwrites)
            .Any(entry => entry.TargetType == PermissionTarget.Role && entry.TargetId == role.Id);

        if (hasOverwrite)
            throw new UnauthorizedAccessException("The Gazette role has a channel overwrite.");
    }

    private static bool HasRole(IGuildUser? member, ulong role) => member is not null && member.RoleIds.Contains(role);

    private static async Task ApplyAsync(SocketGuild guild, RestGuildUser member, ulong role, bool subscribe, RequestOptions options)
    {
        if (subscribe)
        {
            CheckRole(guild, guild.GetRole(role) ?? throw new InvalidOperationException("Role not yet cached."));
            await member.AddRoleAsync(role, options);
        }
        else
            await member.RemoveRoleAsync(role, options);
    }

    private Task RoleDeletedAsync(SocketRole role)
    {
        if (_roles.TryGetValue(role.Guild.Id, out ulong bound) && role.Id == bound)
            game.Refresh(role.Guild.Id, RefreshScope.Configuration);

        return Task.CompletedTask;
    }

    private async Task MemberUpdatedAsync(Cacheable<SocketGuildUser, ulong> before, SocketGuildUser after)
    {
        if (!_roles.TryGetValue(after.Guild.Id, out ulong role))
            return;

        bool held = before.HasValue && ((IGuildUser)before.Value).RoleIds.Contains(role);
        bool holds = ((IGuildUser)after).RoleIds.Contains(role);

        if (held == holds)
            return;

        if (before.HasValue && holds && !KnownSubscriber(after.Guild.Id, after.Id))
            await RecordGrantAsync(after.Guild.Id, after.Id, role);

        CheckMember(after.Guild.Id, after.Id, held ? role : 0);
    }

    private async Task RecordGrantAsync(ulong guild, ulong user, ulong role)
    {
        // Record the positive delta before a subsequent departure or deletion can erase it from the cache.
        // Revision zero may insert a manual grant, but cannot replace a button choice or a newer binding.
        GazetteSubscriber grant = new GazetteSubscriber(guild, user, Subscribed: true, Revision: 0, AppliedRoleId: null, Absent: false);

        try
        {
            await game.ObserveSubscriberAsync(role, grant, present: true, holdsRole: true, externalRemoval: false, _stopping);
        }
        catch (Exception ex) when (!_stopping.IsCancellationRequested)
        {
            _log.Warning("Gazette grant unconfirmed for guild {GuildId} role {RoleId} ({FailureType})", guild, role, ex.GetType().Name);
        }
    }

    private Task JoinedAsync(SocketGuildUser member) => PresenceChangedAsync(member.Guild.Id, member.Id);

    private Task LeftAsync(SocketGuild guild, SocketUser user) => PresenceChangedAsync(guild.Id, user.Id);

    private bool KnownSubscriber(ulong guild, ulong user) =>
        _subscribers.TryGetValue(guild, out HashSet<ulong>? choices) && choices.Contains(user);

    private Task PresenceChangedAsync(ulong guild, ulong user)
    {
        if (KnownSubscriber(guild, user))
            CheckMember(guild, user, removal: null);

        return Task.CompletedTask;
    }

    private void CheckMember(ulong guild, ulong user, ulong? removal)
    {
        _memberChanges[(guild, user)] = removal;
        game.Refresh(guild);
    }

    private void RetryCirculation(DateTimeOffset now)
    {
        foreach ((ulong guild, DateTimeOffset retry) in _circulationRetries)
            if (now >= retry)
            {
                _circulationRetries.Remove(guild);
                game.Refresh(guild, RefreshScope.Configuration);
            }
    }

    private async Task<bool> CirculationAsync(SocketGuild guild, CrabSettings settings, bool scoresOnly, ILogger log, CancellationToken ct)
    {
        if (scoresOnly && settings.GazetteRoleId.HasValue)
            return false;

        RequestOptions options = new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit };

        try
        {
            ulong role = await EnsureRoleAsync(guild, settings, options, ct);
            _roles[guild.Id] = role;

            if (await RestoreAsync(guild, role, options, log, ct))
            {
                _circulationRetries.Remove(guild.Id);
                return true;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Role faults must not block redactions, permanent boards, or silent repairs.
            string reason = ex is UnauthorizedAccessException ? ex.Message : ex.GetType().Name;
            log.Warning("Gazette circulation blocked for role {RoleId} ({Reason})", settings.GazetteRoleId, reason);
        }

        _circulationRetries.TryAdd(guild.Id, clock.GetUtcNow().AddSeconds(30));
        return false;
    }

    private async Task<ulong> EnsureRoleAsync(SocketGuild guild, CrabSettings settings, RequestOptions options, CancellationToken ct)
    {
        RestGuild current = await ReadGuildAsync(guild.Id, options);
        IRole? role = settings.GazetteRoleId is { } id ? current.GetRole(id) : null;

        if (role is null)
        {
            role = await RecoverOrCreateAsync(current, settings, options, ct);
            CheckRole(guild, role);
            await game.SaveGazetteRoleAsync(settings, creation: null, role.Id, ct);
            _roles[guild.Id] = role.Id;
        }

        CheckRole(guild, role);

        if (!string.Equals(role.Name, GazetteRole, StringComparison.Ordinal) || role.IsHoisted || role.IsMentionable)
            await role.ModifyAsync(
                properties =>
                {
                    properties.Name = GazetteRole;
                    properties.Hoist = false;
                    properties.Mentionable = false;
                },
                options);

        return role.Id;
    }

    private async Task<RestGuild> ReadGuildAsync(ulong id, RequestOptions options)
    {
        RestGuild current = await client.Rest.GetGuildAsync(id, options);

        // A REST guild includes its complete role collection. Reject an incomplete/unavailable response.
        if (current is null || current.Id != id || current.GetRole(id) is null)
            throw new InvalidDataException("Could not verify the guild role list.");

        return current;
    }

    private async Task<IRole> RecoverOrCreateAsync(RestGuild guild, CrabSettings settings, RequestOptions options, CancellationToken ct)
    {
        // Only this attempt's random temporary name is recoverable. Never adopt by the final emoji name.
        if (settings.GazetteRoleCreation is null)
            await game.SaveGazetteRoleAsync(settings, Guid.NewGuid(), roleId: null, ct);

        string temporary = $"crab-gazette-{settings.GazetteRoleCreation:N}";

        IEnumerable<(ulong Id, string Name)> candidates = guild.Roles
            .Select(role => (role.Id, role.Name));

        if (TemporaryRole(candidates, temporary).TryGet(out ulong id))
            return guild.GetRole(id);

        return await guild.CreateRoleAsync(
            temporary,
            GuildPermissions.None,
            isHoisted: false,
            isMentionable: false,
            options: options);
    }

    private async Task<bool> RestoreAsync(SocketGuild guild, ulong role, RequestOptions options, ILogger log, CancellationToken ct)
    {
        GazetteSubscriber[] rows = await records.SubscribersAsync(guild.Id, ct);

        Dictionary<ulong, GazetteSubscriber> known = rows
            .ToDictionary(row => row.UserId);

        _subscribers[guild.Id] = [.. known.Keys];
        CheckKnownHolders(guild, role, known);
        Dictionary<ulong, GazetteSubscriber> changes = PendingChanges(guild, role, known);
        int failures = 0;

        // Continue past failures in other batches. Successfully applied grants need no cursor on restart.
        ulong cursor = _lastRestored.GetValueOrDefault(guild.Id);

        IEnumerable<GazetteSubscriber> batch = changes.Values
            .OrderBy(row => row.UserId <= cursor)
            .ThenBy(row => row.UserId)
            .Take(BatchSize);

        foreach (GazetteSubscriber row in batch)
        {
            try
            {
                await ReconcileMemberAsync(guild, row, role, options, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failures++;
                log.Warning("Gazette role {RoleId} membership pending ({FailureType})", role, ex.GetType().Name);
            }

            _lastRestored[guild.Id] = row.UserId;
        }

        if (changes.Count > BatchSize && failures < BatchSize)
            game.Refresh(guild.Id);

        if (failures > 0)
            log.Warning("Gazette role {RoleId} restore pending for {Count} members", role, failures + Math.Max(changes.Count - BatchSize, val2: 0));

        return failures == 0 && changes.Count <= BatchSize;
    }

    private Dictionary<ulong, GazetteSubscriber> PendingChanges(SocketGuild guild, ulong role, Dictionary<ulong, GazetteSubscriber> known)
    {
        Dictionary<ulong, GazetteSubscriber> changes = known.Values
            .Where(row => row.Pending(role))
            .ToDictionary(row => row.UserId);

        foreach (((ulong Guild, ulong User) key, ulong? change) in _memberChanges)
        {
            if (key.Guild != guild.Id)
                continue;

            GazetteSubscriber? choice = known.GetValueOrDefault(key.User);

            if (choice is not null || (change == 0 && HasRole(guild.GetUser(key.User), role)))
                changes[key.User] =
                    choice ?? new GazetteSubscriber(guild.Id, key.User, Subscribed: true, Revision: 0, AppliedRoleId: null, Absent: false);
            else
                _memberChanges.TryRemove(new KeyValuePair<(ulong, ulong), ulong?>(key, change));
        }

        return changes;
    }

    private void CheckKnownHolders(SocketGuild guild, ulong role, Dictionary<ulong, GazetteSubscriber> known)
    {
        if (!guild.HasAllMembers || !_checkHolders.TryRemove(guild.Id, out _))
            return;

        // A complete cache can identify possible manual grants and returns. A cache diff cannot unsubscribe.
        foreach (SocketGuildUser member in guild.Users)
        {
            bool holds = HasRole(member, role);

            if (known.TryGetValue(member.Id, out GazetteSubscriber? row))
            {
                if (row.Absent || (row.Subscribed && !holds))
                    _memberChanges.TryAdd((guild.Id, member.Id), value: 0);
            }
            else if (holds)
                _memberChanges.TryAdd((guild.Id, member.Id), value: 0);
        }
    }

    private async Task ReconcileMemberAsync(
        SocketGuild guild,
        GazetteSubscriber row,
        ulong role,
        RequestOptions options,
        CancellationToken ct)
    {
        (ulong Id, ulong UserId) key = (guild.Id, row.UserId);
        ulong? removal = _memberChanges.GetValueOrDefault(key);
        RestGuildUser? member = await FindMemberAsync(row, options);
        bool holds = HasRole(member, role);
        bool removed = member is not null && !holds && removal == role && row.AppliedRoleId == role;

        if (removed)
        {
            // The role must still exist *after* seeing the member without it. Deletion cascades cannot unsubscribe.
            RestGuild current = await ReadGuildAsync(guild.Id, options);

            if (current.GetRole(role) is null)
            {
                game.Refresh(guild.Id, RefreshScope.Configuration);
                throw new InvalidOperationException("Role deleted during subscriber verification.");
            }
        }
        else if (member is not null && row.Revision != 0 && row.Subscribed != holds)
        {
            if (!await game.StillRequestedAsync(row, role, ct))
                return;

            await ApplyAsync(guild, member, role, row.Subscribed, options);
            holds = row.Subscribed;
        }

        await game.ObserveSubscriberAsync(role, row, member is not null, holds, removed, ct);
        _memberChanges.TryRemove(new KeyValuePair<(ulong, ulong), ulong?>(key, removal));
    }

    private async Task<RestGuildUser?> FindMemberAsync(GazetteSubscriber row, RequestOptions options)
    {
        try
        {
            return await client.Rest.GetGuildUserAsync(row.GuildId, row.UserId, options);
        }
        catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.UnknownMember)
        {
            return null;
        }
    }
}