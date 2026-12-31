namespace Sentry;

internal sealed partial class Sudo
{
    private enum Operation { Idle, Adding, Checking }
    private enum Outcome { Active, Resolved, Retry, AlertOwner }

    private sealed class Lease(Duty duty)
    {
        internal Duty Duty { get; set; } = duty;
        internal Operation Operation { get; set; }
        internal DateTimeOffset Due { get; set; }
        internal DateTimeOffset RateLimit { get; set; }
        internal DateTimeOffset NextAlert { get; set; }
        internal int Failures { get; set; }

        internal Access StatusAt(DateTimeOffset now)
        {
            if (Duty.Ending || now >= Duty.Until)
                return Access.Unresolved;

            if (Duty.Confirmed)
                return Access.Active;

            return Operation == Operation.Adding ? Access.Pending : Access.Unresolved;
        }

        internal Guid End()
        {
            if (!Duty.Ending)
            {
                Duty = Duty with { Ending = true };
                Due = default;
            }

            return Duty.Id;
        }

        internal void Schedule(Outcome outcome, DateTimeOffset now, TimeSpan delay)
        {
            Operation = Operation.Idle;
            Due = now + delay;
            if (outcome == Outcome.Active && Duty.Ending)
                Due = now;
            else if ((outcome == Outcome.Active || StatusAt(now) == Access.Active) && Duty.Until < Due)
                Due = Duty.Until;
        }
    }

    internal Task[] StartDue()
    {
        Lease[] due;
        lock (_gate)
        {
            ExpireLinks();
            DateTimeOffset now = clock.GetUtcNow();
            due = _leases
                .Where(lease => lease.Operation == Operation.Idle && now >= lease.Due && now >= lease.RateLimit)
                .ToArray();
            foreach (Lease lease in due)
                lease.Operation = Operation.Checking;
        }

        return due
            .Select(CheckAsync)
            .ToArray();
    }

    private async Task CheckAsync(Lease lease)
    {
        Outcome outcome;
        TimeSpan delay;
        try
        {
            outcome = await ReconcileAsync(lease);
            lease.Failures = 0;
            delay = TimeSpan.FromSeconds(15);
        }
        catch (Exception error)
        {
            if (error is RateLimited limit)
                lease.RateLimit = clock.GetUtcNow() + limit.Delay;

            delay = Retry(lease);
            outcome = lease.Failures >= 3 ? Outcome.AlertOwner : Outcome.Retry;
        }

        lock (_gate)
        {
            DateTimeOffset now = clock.GetUtcNow();
            lease.Schedule(outcome, now, delay);
            if (outcome != Outcome.AlertOwner || now < lease.NextAlert)
                return;

            lease.NextAlert = now.AddMinutes(15);
        }

        Console.Error.WriteLine("A role duty needs owner attention. Inspect Sentry and Discord.");
        try
        {
            await discord.AlertAsync(lease.Duty);
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Owner alert delivery failed.");
            lock (_gate)
                lease.NextAlert = clock.GetUtcNow().AddMinutes(1);
        }
    }

    private static TimeSpan Retry(Lease lease)
    {
        lease.Failures++;
        return TimeSpan.FromSeconds(Math.Min(60, 1 << Math.Min(lease.Failures, 6)));
    }

    private async Task<Outcome> ReconcileAsync(Lease lease)
    {
        Duty duty = lease.Duty;
        if (duty.GuildId != settings.GuildId)
            return Outcome.AlertOwner;

        RoleCheck check = await discord.InspectAsync(duty.UserId, duty.RoleId);
        if (check.GuildId != duty.GuildId)
            return Outcome.AlertOwner;

        if (!check.Role.HasValue)
        {
            await ForgetAsync(lease);
            return Outcome.Resolved;
        }

        if (!check.Member.TryGet(out Member? member) || !member.Roles.Contains(duty.RoleId))
        {
            if (!duty.Confirmed)
                return Outcome.AlertOwner;

            await ForgetAsync(lease);
            return Outcome.Resolved;
        }

        lock (_gate)
        {
            if (lease.StatusAt(clock.GetUtcNow()) == Access.Active && check.MayKeep(settings, duty))
                return Outcome.Active;

            lease.End();
        }

        return await WithdrawAsync(lease, duty, check);
    }

    private async Task<Outcome> WithdrawAsync(Lease lease, Duty duty, RoleCheck check)
    {
        if (duty.Confirmed && !duty.Ending)
            await MarkEndingAsync(duty.Id);

        if (!check.CanManage(settings, duty.RoleId))
            return Outcome.AlertOwner;

        await discord.RemoveAsync(duty);
        if (!duty.Confirmed)
            return Outcome.AlertOwner;

        await ForgetAsync(lease);
        return Outcome.Resolved;
    }

    private async Task MarkEndingAsync(Guid id)
    {
        try
        {
            await store.EndAsync([id]);
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Could not persist the end request. Continuing withdrawal.");
        }
    }

    private async Task ForgetAsync(Lease lease)
    {
        await store.CompleteAsync(lease.Duty.Id);
        lock (_gate)
            _leases.Remove(lease);
    }
}

internal sealed class CleanupWorker(Sudo sudo) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        List<Task> running = [];
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                running.RemoveAll(task => task.IsCompletedSuccessfully);
                running.AddRange(sudo.StartDue());
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        finally
        {
            await Task.WhenAll(running);
        }
    }
}