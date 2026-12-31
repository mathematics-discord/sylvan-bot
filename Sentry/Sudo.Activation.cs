using DotNext;

namespace Sentry;

internal sealed partial class Sudo
{
    internal async Task<Optional<Guid>> RequestAsync(ulong userId, string key, Optional<int> minutes)
    {
        if (!settings.Mapping(userId).TryGet(out Identity? identity) || !settings.Find(key).TryGet(out Capability? capability))
            return Optional<Guid>.None;

        int duration = capability.Duration(minutes);
        Approval approval = new Approval(userId, key, clock.GetUtcNow());
        lock (_gate)
        {
            ExpireLinks();
            if (!_enabled || duration == 0 || Busy(userId, capability))
                return Optional<Guid>.None;

            _pending.Add(approval);
        }

        try
        {
            RoleCheck check = await discord.InspectAsync(userId, capability.RoleId);
            lock (_gate)
            {
                ExpireLinks();
                if (!_pending.Contains(approval) || !check.CanGrant(settings, capability, userId))
                    return Optional<Guid>.None;

                approval.Request = new Request(identity, capability, duration, check.Member.Value, check.GuildName, check.Role.Value.Name);
                return approval.Link;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (!approval.Request.HasValue)
                    _pending.Remove(approval);
            }
        }
    }

    internal Optional<Review> Review(Guid link)
    {
        lock (_gate)
        {
            Approval? approval = Available(link);
            return approval == null ? Optional<Review>.None : new Review(approval.Request, approval.Deadline);
        }
    }

    internal Optional<Guid> Confirm(Guid link)
    {
        lock (_gate)
        {
            Approval? approval = Available(link);
            return approval == null ? Optional<Guid>.None : approval.Confirm(clock.GetUtcNow());
        }
    }

    private Approval? Available(Guid link)
    {
        ExpireLinks();
        return _pending.Find(approval => approval.Link == link && approval.Available);
    }

    internal void Reject(Guid challenge)
    {
        if (challenge == Guid.Empty)
            return;

        lock (_gate)
            _pending.RemoveAll(approval => approval.Challenge == challenge);
    }

    internal async Task<ApprovalResult> CompleteAsync(Guid challenge, Passkey passkey, CancellationToken cancellation = default)
    {
        if (challenge == Guid.Empty)
            return ApprovalResult.Denied;

        Approval? approval;
        DateTimeOffset approvedAt;
        lock (_gate)
        {
            approval = _pending.Find(item => item.Challenge == challenge);
            if (approval == null)
                return ApprovalResult.Denied;

            approvedAt = clock.GetUtcNow();
            bool accepted = approval.Consume(passkey, approvedAt) && !cancellation.IsCancellationRequested;
            if (!accepted || !approval.Request.HasValue)
            {
                _pending.Remove(approval);
                return accepted ? ApprovalResult.Identity : ApprovalResult.Denied;
            }
        }

        try
        {
            return await GrantAsync(approval, approvedAt, cancellation);
        }
        finally
        {
            lock (_gate)
                _pending.Remove(approval);
        }
    }

    private async Task<ApprovalResult> GrantAsync(Approval approval, DateTimeOffset approvedAt, CancellationToken cancellation)
    {
        Request request = approval.Request.Value;
        Capability capability = request.Capability;
        RoleCheck check = await discord.InspectAsync(approval.UserId, capability.RoleId);
        if (!check.CanGrant(settings, capability, approval.UserId) || check.Member.Value.JoinedUtcTicks != request.Account.JoinedUtcTicks
            || settings.Mapping(approval.UserId) != request.Identity)
            return ApprovalResult.Denied;

        Duty duty = new Duty(
            Guid.NewGuid(), settings.GuildId, approval.UserId, capability.RoleId, capability.Key, capability.Permissions,
            request.Account.JoinedUtcTicks, Duty.Fingerprint(request.Identity.Subject), approvedAt.AddMinutes(request.Minutes));
        lock (_gate)
        {
            if (!CanDispatch(approval, duty, cancellation))
                return ApprovalResult.Denied;
        }

        await store.RecordAsync(duty);

        Lease lease = new Lease(duty) { Operation = Operation.Adding };
        Task<AddResult>? submission = null;
        lock (_gate)
        {
            if (CanDispatch(approval, duty, cancellation))
            {
                _pending.Remove(approval);
                _leases.Add(lease);
                submission = SubmitAsync(duty);
            }
        }

        if (submission == null)
        {
            await store.CompleteAsync(duty.Id);
            return ApprovalResult.Denied;
        }

        return await FinishAsync(lease, submission);
    }

    private bool CanDispatch(Approval approval, Duty duty, CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();
        return _enabled && _pending.Contains(approval) && now < approval.Deadline && now < duty.Until && !cancellation.IsCancellationRequested;
    }

    private async Task<AddResult> SubmitAsync(Duty duty)
    {
        try
        {
            return await discord.AddAsync(duty);
        }
        catch (Exception)
        {
            return AddResult.Uncertain;
        }
    }

    private async Task<ApprovalResult> FinishAsync(Lease lease, Task<AddResult> submission)
    {
        AddResult result = await submission;
        try
        {
            if (result == AddResult.Rejected)
            {
                await ForgetAsync(lease);
                return ApprovalResult.Denied;
            }

            if (result == AddResult.Granted)
            {
                await store.ConfirmAsync(lease.Duty.Id);
                lock (_gate)
                {
                    lease.Duty = lease.Duty with { Confirmed = true };
                    if (lease.StatusAt(clock.GetUtcNow()) == Access.Active)
                        return ApprovalResult.Active;
                }
            }
        }
        catch (Exception)
        {
            if (result == AddResult.Granted)
            {
                lock (_gate)
                    lease.Duty = lease.Duty with { Confirmed = true, Ending = true };
            }

            Console.Error.WriteLine("Could not record a Discord result. Cleanup required.");
        }
        finally
        {
            lock (_gate)
                lease.Operation = Operation.Idle;
        }

        return ApprovalResult.Unresolved;
    }
}