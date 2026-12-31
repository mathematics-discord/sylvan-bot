using NUnit.Framework;

namespace Sentry.Tests;

public sealed partial class SudoTests
{
    [TestCase("expired")]
    [TestCase("eligibility")]
    [TestCase("rejoined")]
    [TestCase("permission-drift")]
    [TestCase("mapping")]
    [TestCase("remapped")]
    [TestCase("role-changed")]
    [TestCase("capability-removed")]
    public async Task RecoveryWithdrawsTheOriginalRoleOnLossOrExpiry(string cause)
    {
        await ActivateAsync();
        Settings settings = Config;
        switch (cause)
        {
            case "expired":
                _clock.Advance(60);
                break;
            case "eligibility":
                _discord.User = _discord.User with { Roles = [20] };
                break;
            case "rejoined":
                _discord.User = _discord.User with { JoinedUtcTicks = 99 };
                break;
            case "permission-drift":
                _discord.Target = _discord.Target with { Permissions = Settings.Administrator };
                break;
            case "mapping":
                settings = Config with { Identities = [] };
                break;
            case "remapped":
                settings = Config with { Identities = [Account with { Subject = "different" }] };
                break;
            case "role-changed":
                settings = Config with { Capabilities = [First with { RoleId = 99 }] };
                break;
            case "capability-removed":
                settings = Config with { Capabilities = [] };
                break;
        }

        Sudo restarted = new Sudo(settings, _discord, _store, _clock);
        await restarted.RecoverAsync();
        Assert.That(restarted.Overview().Enabled, Is.False);
        await Task.WhenAll(restarted.StartDue());
        Assert.That(_discord.Removes
            .Single().RoleId, Is.EqualTo(20UL));
        Assert.That(_discord.Adds, Has.Count.EqualTo(1));
        Assert.That(_store.Rows, Is.Empty);
        Assert.That(restarted.StatusFor(10), Is.Empty);
    }

    [Test]
    public async Task StatusAndEndStillWorkWhenDisabledWithoutMappingOrStandingRole()
    {
        await ActivateAsync();
        _discord.User = _discord.User with { Roles = [20] };
        Sudo restarted = new Sudo(Config with { Identities = [], Capabilities = [] }, _discord, _store, _clock);
        await restarted.RecoverAsync();
        Assert.That(restarted.Choices(10, [], true, string.Empty), Is.EqualTo(new[] { "first" }));
        Assert.That(restarted.StatusFor(10)
            .Single().Key, Is.EqualTo("first"));
        Assert.That(await restarted.EndAsync(10, "first"), Is.EqualTo(Access.Unresolved));
        Assert.That(restarted.StatusFor(10)
            .Single().Access, Is.EqualTo(Access.Unresolved));

        Sudo again = new Sudo(Config, _discord, _store, _clock);
        _discord.User = _discord.User with { Roles = [20, 31] };
        await again.RecoverAsync();
        await Task.WhenAll(again.StartDue());
        Assert.That(_discord.Removes
            .Single().RoleId, Is.EqualTo(20UL));
        Assert.That(_store.Rows, Is.Empty);
    }

    [Test]
    public async Task RestartCancelsChallengesAndNeverReplaysOrRestores()
    {
        await ActivateAsync();
        Guid pending = await ChallengeAsync("second");
        Sudo restarted = new Sudo(Config, _discord, _store, _clock);
        await restarted.RecoverAsync();
        _clock.Advance(1);
        restarted.Enable();
        Assert.That(await restarted.CompleteAsync(pending, Valid with { AuthTime = 1002 }), Is.EqualTo(ApprovalResult.Denied));
        await Task.WhenAll(restarted.StartDue());
        Assert.That(restarted.Overview().Active, Is.EqualTo(1));
        _discord.User = _discord.User with { Roles = [31] };
        _clock.Advance(15);
        await Task.WhenAll(restarted.StartDue());
        Assert.That(restarted.StatusFor(10), Is.Empty);
        Assert.That(_discord.Adds, Has.Count.EqualTo(1));
        Assert.That(_discord.Removes, Is.Empty);
        Assert.That(_store.Rows, Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AmbiguousAddRemainsBlockedAcrossAbsentReadsRestartAndLatePresence(bool timeout)
    {
        Guid challenge = await ChallengeAsync();
        _discord.Adding = timeout ? Task.FromException<AddResult>(new TimeoutException()) : Task.FromResult(AddResult.Uncertain);
        _clock.Advance(1);
        Assert.That(await _sudo.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Unresolved));
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_discord.Alerts, Has.Count.EqualTo(1));
        Assert.That(_discord.Removes, Is.Empty);
        Assert.That(_store.Rows.Values
            .Single().Confirmed, Is.False);
        _discord.Left = true;
        _clock.Advance(3600);
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_store.Rows, Has.Count.EqualTo(1));

        Sudo restarted = new Sudo(Config, _discord, _store, _clock);
        await restarted.RecoverAsync();
        restarted.Enable();
        _discord.Left = false;
        await Task.WhenAll(restarted.StartDue());
        Assert.That((await restarted.RequestAsync(10, "first", 1)).HasValue, Is.False);
        _discord.User = _discord.User with { Roles = [31, 20] };
        _clock.Advance(15);
        await Task.WhenAll(restarted.StartDue());
        Assert.That(_discord.Removes
            .Single().RoleId, Is.EqualTo(20UL));
        Assert.That(_discord.Adds, Has.Count.EqualTo(1));
        Assert.That(restarted.StatusFor(10)
            .Single().Access, Is.EqualTo(Access.Unresolved));
        _discord.Deleted = true;
        _clock.Advance(15);
        await Task.WhenAll(restarted.StartDue());
        Assert.That(_store.Rows, Is.Empty);
        Assert.That(restarted.StatusFor(10), Is.Empty);
    }

    [TestCase("protected")]
    [TestCase("standing")]
    [TestCase("foreign")]
    [TestCase("managed")]
    [TestCase("hierarchy")]
    public async Task BlockedRemovalKeepsTheDutyAndAlertsTheOwner(string reason)
    {
        await ActivateAsync();
        _clock.Advance(60);
        Settings settings = Config;
        switch (reason)
        {
            case "protected":
                settings = Config with { Capabilities = [], ProtectedRoles = [20] };
                break;
            case "standing":
                settings = Config with { Capabilities = [Second with { StandingRoles = [20] }] };
                break;
            case "foreign":
                settings = Config with { GuildId = 100 };
                break;
            case "managed":
                _discord.Target = _discord.Target with { Managed = true };
                break;
            case "hierarchy":
                _discord.BotPosition = 3;
                break;
        }

        settings.Validate(true);
        Sudo restarted = new Sudo(settings, _discord, _store, _clock);
        await restarted.RecoverAsync();
        await Task.WhenAll(restarted.StartDue());
        Assert.That(_discord.Removes, Is.Empty);
        Assert.That(_discord.Alerts
            .Single().RoleId, Is.EqualTo(20UL));
        Assert.That(_store.Rows, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task UnknownIsNotAbsenceAndPersistentFailureAlertsThenRetries()
    {
        await ActivateAsync();
        _clock.Advance(60);
        _discord.Reading = _ => Task.FromException(new TimeoutException());
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_store.Rows, Has.Count.EqualTo(1));
        Assert.That(_sudo.StatusFor(10)
            .Single().Access, Is.EqualTo(Access.Unresolved));
        Assert.That(_sudo.StartDue(), Is.Empty);

        _discord.Reading = _ => Task.CompletedTask;
        _discord.Removing = Task.FromException(new IOException());
        _clock.Advance(2);
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_store.Rows.Values
            .Single().Ending, Is.True);
        _clock.Advance(4);
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_discord.Alerts, Has.Count.EqualTo(1));
        _discord.Removing = Task.CompletedTask;
        _clock.Advance(8);
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_discord.Removes, Has.Count.EqualTo(3));
        Assert.That(_store.Rows, Is.Empty);
    }

    [Test]
    public async Task EndCannotBypassTheDiscordRetryDelay()
    {
        await ActivateAsync();
        _discord.Reading = _ => Task.FromException(new RateLimited(TimeSpan.FromSeconds(75)));
        await Task.WhenAll(_sudo.StartDue());
        await _sudo.EndAsync(10, "first");
        _clock.Advance(74);
        Assert.That(_sudo.StartDue(), Is.Empty);
        _clock.Advance(1);
        _discord.Reading = _ => Task.CompletedTask;
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_discord.Removes, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task StalledInspectionDoesNotDelayAnotherExpiryOrStartAnotherCheckForTheSameDuty()
    {
        await ActivateAsync();
        await ActivateAsync("second");
        TaskCompletionSource stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _discord.Reading = role => role == 20 ? stalled.Task : Task.CompletedTask;
        Task[] running = _sudo.StartDue();
        _clock.Advance(60);
        await Task.WhenAll(_sudo.StartDue());
        Assert.That(_discord.Removes
            .Single().RoleId, Is.EqualTo(21UL));
        Assert.That(_sudo.StartDue(), Is.Empty);
        stalled.SetResult();
        await Task.WhenAll(running);
        Assert.That(_discord.Removes, Has.Count.EqualTo(2));
        Assert.That(_store.Rows, Is.Empty);
    }
}