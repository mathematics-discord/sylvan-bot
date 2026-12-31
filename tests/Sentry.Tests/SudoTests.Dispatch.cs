using DotNext;
using NUnit.Framework;

namespace Sentry.Tests;

public sealed partial class SudoTests
{
    [Test]
    public async Task StartDisabledAndNeverReviveADrainedChallenge()
    {
        Sudo disabled = new Sudo(Config, _discord, _store, _clock);
        Assert.That(disabled.Overview().Enabled, Is.False);
        Assert.That((await disabled.RequestAsync(10, "first", 1)).HasValue, Is.False);
        Guid challenge = await ChallengeAsync();
        await _sudo.DrainAsync();
        _sudo.Enable();
        _clock.Advance(2);
        Assert.That(await _sudo.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Adds, Is.Empty);
    }

    [TestCase("end")]
    [TestCase("drain")]
    public async Task CannotFinishCreatingACancelledRequest(string operation)
    {
        TaskCompletionSource read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _discord.Reading = _ => read.Task;
        Task<Optional<Guid>> request = _sudo.RequestAsync(10, "first", 1);
        Assert.That(_sudo.Overview().Pending, Is.EqualTo(1));
        if (operation == "drain")
        {
            await _sudo.DrainAsync();
            _sudo.Enable();
        }
        else
            Assert.That(await _sudo.EndAsync(10, "first"), Is.EqualTo(Access.Pending));

        read.SetResult();
        Assert.That((await request).HasValue, Is.False);
        Assert.That(_sudo.StatusFor(10), Is.Empty);
    }

    [TestCase("end")]
    [TestCase("drain")]
    public async Task CancellationDuringTheLastDiscordReadDoesNotWriteADuty(string operation)
    {
        Guid challenge = await ChallengeAsync();
        TaskCompletionSource read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _discord.Reading = _ => read.Task;
        _store.Saving = Task.FromException(new IOException("Cancelled requests must not reach the store."));
        _clock.Advance(1);
        Task<ApprovalResult> completing = _sudo.CompleteAsync(challenge, Valid);
        if (operation == "drain")
        {
            await _sudo.DrainAsync();
            _sudo.Enable();
        }
        else
            Assert.That(await _sudo.EndAsync(10, "first"), Is.EqualTo(Access.Pending));

        read.SetResult();
        Assert.That(await completing, Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Adds, Is.Empty);
    }

    [TestCase("end")]
    [TestCase("drain")]
    [TestCase("challenge-expired")]
    [TestCase("duration-expired")]
    [TestCase("aborted")]
    public async Task RevocationOrExpiryDuringTheDurableWritePreventsSubmission(string operation)
    {
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        Guid challenge = await ChallengeAsync();
        TaskCompletionSource saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.Saving = saved.Task;
        _clock.Advance(1);
        Task<ApprovalResult> completing = _sudo.CompleteAsync(challenge, Valid, cancellation.Token);
        Assert.That(completing.IsCompleted, Is.False);
        Assert.That(_discord.Adds, Is.Empty);
        switch (operation)
        {
            case "end":
                Assert.That(await _sudo.EndAsync(10, "first"), Is.EqualTo(Access.Pending));
                break;
            case "drain":
                await _sudo.DrainAsync();
                _sudo.Enable();
                break;
            case "challenge-expired":
                _clock.Advance(119);
                break;
            case "duration-expired":
                _clock.Advance(60);
                break;
            case "aborted":
                cancellation.Cancel();
                break;
        }

        saved.SetResult();
        Assert.That(await completing, Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Adds, Is.Empty);
        Assert.That(_store.Rows, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task IfDispatchWinsTheDutyAlreadyExistsAndEndSurvivesTheReceipt(bool drain)
    {
        Guid challenge = await ChallengeAsync();
        TaskCompletionSource<AddResult> submitted = new TaskCompletionSource<AddResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _discord.Adding = submitted.Task;
        _clock.Advance(1);
        Task<ApprovalResult> completing = _sudo.CompleteAsync(challenge, Valid);
        Duty duty = _store.Rows.Values
            .Single();
        Assert.That(duty.Confirmed, Is.False);
        Assert.That(_discord.Adds
            .Single(), Is.EqualTo(duty));
        Assert.That(_sudo.StatusFor(10)
            .Single().Access, Is.EqualTo(Access.Pending));
        if (drain)
            await _sudo.DrainAsync();
        else
            Assert.That(await _sudo.EndAsync(10, "first"), Is.EqualTo(Access.Unresolved));

        Assert.That(_store.Rows[duty.Id].Ending, Is.True);
        Assert.That(_sudo.StatusFor(10)
            .Single().Access, Is.EqualTo(Access.Unresolved));
        submitted.SetResult(AddResult.Granted);
        Assert.That(await completing, Is.EqualTo(ApprovalResult.Unresolved));
        Assert.That(_store.Rows[duty.Id].Ending, Is.True);
        Assert.That(_store.Rows[duty.Id].Confirmed, Is.True);
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_discord.Removes
            .Single().Id, Is.EqualTo(duty.Id));
        Assert.That(_store.Rows, Is.Empty);
    }

    [Test]
    public async Task DatabaseFailureBeforeDispatchNeverAdds()
    {
        Guid challenge = await ChallengeAsync();
        _store.Saving = Task.FromException(new IOException());
        _clock.Advance(1);
        await Assert.ThrowsAsync<IOException>(() => _sudo.CompleteAsync(challenge, Valid));
        Assert.That(_discord.Adds, Is.Empty);
        Assert.That(_sudo.StatusFor(10), Is.Empty);
    }

    [Test]
    public async Task FailedReceiptStillLeavesCleanupResponsible()
    {
        Guid challenge = await ChallengeAsync();
        _store.Confirming = Task.FromException(new IOException());
        _clock.Advance(1);
        Assert.That(await _sudo.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Unresolved));
        Assert.That(_store.Rows.Values
            .Single().Confirmed, Is.False);
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_discord.Removes
            .Single().RoleId, Is.EqualTo(20UL));
        Assert.That(_sudo.Overview().Unresolved, Is.Zero);
        Assert.That(_store.Rows, Is.Empty);
    }

    [Test]
    public async Task RejectedWriteIsNeverReplayedOrReportedActive()
    {
        Guid challenge = await ChallengeAsync();
        _discord.Adding = Task.FromResult(AddResult.Rejected);
        _clock.Advance(1);
        Assert.That(await _sudo.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_sudo.StatusFor(10), Is.Empty);
        Assert.That(_store.Rows, Is.Empty);
        Assert.That(_sudo.StartDue(), Is.Empty);
        Assert.That(_discord.Adds, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ApprovalTimeDeterminesExpiryAndIndependentCapabilitiesDoNotExtendEachOther()
    {
        Guid link = (await _sudo.RequestAsync(10, "first", Optional<int>.None)).Value;
        Assert.That((await _sudo.RequestAsync(10, "first", 2)).HasValue, Is.False);
        Assert.That(_sudo.Choices(10, [31], false, string.Empty), Is.EqualTo(new[] { "second" }));
        Assert.That(_sudo.Choices(10, [], true, "fi"), Is.EqualTo(new[] { "first" }));
        Assert.That(await _sudo.EndAsync(11, "first"), Is.EqualTo(Access.Inactive));
        _clock.Advance(15);
        Guid challenge = _sudo.Confirm(link).Value;
        _clock.Advance(2);
        ApprovalResult result = await _sudo.CompleteAsync(challenge, Valid with { AuthTime = 1016 });
        Assert.That(result, Is.EqualTo(ApprovalResult.Active));
        DateTimeOffset until = _clock.GetUtcNow().AddHours(1);
        Assert.That(_sudo.StatusFor(10)
            .Single().Until, Is.EqualTo(until));
        Assert.That((await _sudo.RequestAsync(10, "first", 90)).HasValue, Is.False);

        await ActivateAsync("second");
        Assert.That(_sudo.Overview().Active, Is.EqualTo(2));
        _clock.Advance(60);
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_discord.Removes
            .Single().RoleId, Is.EqualTo(21UL));
        Assert.That(_sudo.StatusFor(10)
            .Single(), Is.EqualTo(new Status("first", Access.Active, until)));
        Assert.That(_sudo.StatusFor(11), Is.Empty);
    }
}