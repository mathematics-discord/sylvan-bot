using DotNext;

namespace Sentry;

internal enum Access { Pending, Active, Unresolved, Inactive }
internal sealed record Status(string Key, Access Access, DateTimeOffset Until = default);
internal sealed record Overview(bool Enabled, int Pending, int Active, int Unresolved);

internal sealed partial class Sudo(Settings settings, IDiscordRoles discord, IDutyStore store, TimeProvider clock)
{
    private readonly Lock _gate = new Lock();
    private readonly List<Approval> _pending = [];
    private readonly List<Lease> _leases = [];
    private bool _enabled;

    internal async Task RecoverAsync()
    {
        List<Duty> duties = await store.LoadAsync();
        lock (_gate)
        {
            foreach (Duty duty in duties)
                _leases.Add(new Lease(duty));
        }
    }

    internal void Enable()
    {
        lock (_gate)
        {
            _pending.RemoveAll(approval => approval.UserId == 0);
            _enabled = true;
        }
    }

    internal async Task DrainAsync()
    {
        Guid[] ids;
        lock (_gate)
        {
            _enabled = false;
            _pending.Clear();
            ids = _leases
                .Select(lease => lease.End())
                .ToArray();
        }

        if (ids.Length != 0)
            await store.EndAsync(ids);
    }

    internal Optional<Guid> IdentityLink()
    {
        lock (_gate)
        {
            if (_enabled)
                return Optional<Guid>.None;

            ExpireLinks();
            Approval check = new Approval(0, string.Empty, clock.GetUtcNow());
            _pending.Add(check);
            return check.Link;
        }
    }

    internal Overview Overview()
    {
        lock (_gate)
        {
            ExpireLinks();
            DateTimeOffset now = clock.GetUtcNow();
            int active = _leases
                .Count(lease => lease.StatusAt(now) == Access.Active);
            int submitting = _leases
                .Count(lease => lease.StatusAt(now) == Access.Pending);
            int requests = _pending
                .Count(approval => approval.UserId != 0);
            return new Overview(_enabled, requests + submitting, active, _leases.Count - active - submitting);
        }
    }

    internal IReadOnlyList<Status> StatusFor(ulong userId)
    {
        lock (_gate)
        {
            ExpireLinks();
            DateTimeOffset now = clock.GetUtcNow();
            List<Status> results = _pending
                .Where(approval => approval.UserId == userId)
                .Select(approval => new Status(approval.Key, Access.Pending))
                .ToList();
            foreach (Lease lease in _leases)
            {
                if (lease.Duty.GuildId != settings.GuildId || lease.Duty.UserId != userId)
                    continue;

                results.Add(new Status(lease.Duty.Capability, lease.StatusAt(now), lease.Duty.Until));
            }

            return results;
        }
    }

    internal string[] Choices(ulong userId, IReadOnlyCollection<ulong> roles, bool end, string prefix)
    {
        if (end)
            return StatusFor(userId)
                .Select(status => status.Key)
                .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Take(25)
                .ToArray();

        lock (_gate)
        {
            if (!_enabled || !settings.Mapping(userId).HasValue)
                return [];

            ExpireLinks();
            return settings.Capabilities
                .Where(capability => capability.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Where(capability => capability.Eligible(roles) && !roles.Contains(capability.RoleId))
                .Where(capability => !Busy(userId, capability))
                .Select(capability => capability.Key)
                .Take(25)
                .ToArray();
        }
    }

    internal async Task<Access> EndAsync(ulong userId, string key)
    {
        Guid id;
        lock (_gate)
        {
            ExpireLinks();
            if (_pending.RemoveAll(approval => approval.UserId == userId && approval.Key == key) != 0)
                return Access.Pending;

            Lease? lease = _leases.Find(item =>
                item.Duty.GuildId == settings.GuildId && item.Duty.UserId == userId && item.Duty.Capability == key);
            if (lease == null)
                return Access.Inactive;

            id = lease.End();
        }

        await store.EndAsync([id]);
        return Access.Unresolved;
    }

    private void ExpireLinks()
    {
        DateTimeOffset now = clock.GetUtcNow();
        _pending.RemoveAll(approval => now >= approval.Deadline);
    }

    private bool Busy(ulong userId, Capability capability) =>
        _pending.Exists(approval => approval.UserId == userId && approval.Key == capability.Key)
        || _leases.Exists(lease => lease.Duty.UserId == userId &&
            (lease.Duty.Capability == capability.Key || lease.Duty.RoleId == capability.RoleId));
}
