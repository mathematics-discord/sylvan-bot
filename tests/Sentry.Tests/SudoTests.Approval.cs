using DotNext;
using NUnit.Framework;

namespace Sentry.Tests;

public sealed partial class SudoTests
{
    [TestCase(PocketId.Issuer, "staging-subject", "phr", true)]
    [TestCase(PocketId.Issuer, "staging-subject", "otp", false)]
    [TestCase(PocketId.Issuer, "staging-subject", "pwd", false)]
    [TestCase(PocketId.Issuer, "staging-subject", null, false)]
    [TestCase(PocketId.Issuer, "", "phr", false)]
    [TestCase(PocketId.Issuer, "Staging-subject", "phr", false)]
    [TestCase(PocketId.Issuer + "/", "staging-subject", "phr", false)]
    public async Task RequiresTheExactIdentityAndPasskey(string issuer, string subject, string? method, bool accepted)
    {
        Guid id = await ChallengeAsync();
        _clock.Advance(3);
        Passkey passkey = new Passkey(issuer, subject, method == null ? [] : ["other", method], 1001);
        ApprovalResult result = await _sudo.CompleteAsync(id, passkey);
        Assert.That(result, Is.EqualTo(accepted ? ApprovalResult.Active : ApprovalResult.Denied));
        Assert.That(await _sudo.CompleteAsync(id, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Adds.Count, Is.EqualTo(accepted ? 1 : 0));
    }

    [TestCase(119, 1005, true)]
    [TestCase(120, 1005, false)]
    [TestCase(121, 1005, false)]
    [TestCase(10, 999, false)]
    [TestCase(10, 1000, false)]
    [TestCase(10, 1010, true)]
    [TestCase(10, 1011, false)]
    public async Task FreshnessRunsFromConfirmationAndOnlyOnce(int elapsed, long authenticated, bool expected)
    {
        Guid id = await ChallengeAsync();
        _clock.Advance(elapsed);
        ApprovalResult result = await _sudo.CompleteAsync(id, Valid with { AuthTime = authenticated });
        Assert.That(result, Is.EqualTo(expected ? ApprovalResult.Active : ApprovalResult.Denied));
        Assert.That(await _sudo.CompleteAsync(id, Valid), Is.EqualTo(ApprovalResult.Denied));
    }

    [Test]
    public async Task ReviewCannotApproveAndOnlyOneConfirmationCanStartAChallenge()
    {
        Guid link = (await _sudo.RequestAsync(10, "first", 4)).Value;
        Review review = _sudo.Review(link).Value;
        Assert.That(review.Request.Value.Account, Is.EqualTo(_discord.User));
        Assert.That(review.Request.Value.Minutes, Is.EqualTo(4));
        Assert.That(review.Request.Value.Capability, Is.EqualTo(First));
        Assert.That(review.Request.Value.RoleName, Is.EqualTo("staging"));
        Assert.That(await _sudo.CompleteAsync(link, Valid), Is.EqualTo(ApprovalResult.Denied));
        _clock.Advance(10.75);
        int confirmations = 0;
        Guid challenge = default;
        Parallel.For(0, 16, _ =>
        {
            if (_sudo.Confirm(link).TryGet(out Guid id))
            {
                challenge = id;
                Interlocked.Increment(ref confirmations);
            }
        });
        Assert.That(confirmations, Is.EqualTo(1));
        Assert.That(_sudo.Review(link).HasValue, Is.False);
        _clock.Advance(2);
        Assert.That(await _sudo.CompleteAsync(challenge, Valid with { AuthTime = 1010 }), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Adds, Is.Empty);
    }

    [Test]
    public async Task ConcurrentCallbacksCanSubmitOnlyOneAdd()
    {
        Guid id = await ChallengeAsync();
        _clock.Advance(2);
        Task<ApprovalResult>[] calls = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => _sudo.CompleteAsync(id, Valid)))
            .ToArray();
        ApprovalResult[] results = await Task.WhenAll(calls);
        Assert.That(results
            .Count(result => result == ApprovalResult.Active), Is.EqualTo(1));
        Assert.That(_discord.Adds, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task AChallengeDoesNotExtendTheRequestLifetime()
    {
        Guid link = (await _sudo.RequestAsync(10, "first", 1)).Value;
        _clock.Advance(299);
        Guid id = _sudo.Confirm(link).Value;
        _clock.Advance(1);
        Assert.That(await _sudo.CompleteAsync(id, Valid with { AuthTime = 1300 }), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Adds, Is.Empty);
    }

    [Test]
    public async Task RejectingOneChallengeLeavesTheOtherIntactAndRequiresFreshConfirmation()
    {
        Guid first = await ChallengeAsync();
        Guid second = await ChallengeAsync("second");
        _sudo.Reject(first);
        _clock.Advance(1);
        Assert.That(await _sudo.CompleteAsync(first, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(await _sudo.CompleteAsync(Guid.Empty, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(await _sudo.CompleteAsync(second, Valid), Is.EqualTo(ApprovalResult.Active));

        Guid another = await ChallengeAsync();
        Assert.That(await _sudo.CompleteAsync(another, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Adds
            .Single().RoleId, Is.EqualTo(21UL));
    }

    [TestCase(Settings.StagingOrigin)]
    [TestCase(Settings.ProductionOrigin)]
    public async Task PrivateIdentityCheckRequiresDisabledGrantsAndCannotGrantOrLink(string origin)
    {
        Settings settings = Config with { Identities = [], Origin = origin };
        Sudo disabled = new Sudo(settings, _discord, _store, _clock);
        Guid link = disabled.IdentityLink().Value;
        Assert.That(disabled.Review(link).Value.Request.HasValue, Is.False);
        Guid challenge = disabled.Confirm(link).Value;
        Assert.That(disabled.Confirm(link).HasValue, Is.False);
        _clock.Advance(1);
        Assert.That(await disabled.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Identity));
        Assert.That(await disabled.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Denied));
        disabled.Enable();
        Assert.That(disabled.IdentityLink().HasValue, Is.False);
        Assert.That((await disabled.RequestAsync(10, "first", 1)).HasValue, Is.False);
        Assert.That(settings.Identities, Is.Empty);
        Assert.That(_store.Rows, Is.Empty);
        Assert.That(_discord.Reads, Is.Zero);
        Assert.That(_discord.Adds, Is.Empty);
    }

    [TestCase("enable")]
    [TestCase("drain")]
    [TestCase("restart")]
    [TestCase("expire")]
    public async Task IdentityLinksAndOutstandingChallengesAreRevoked(string action)
    {
        Settings settings = Config with { Origin = Settings.ProductionOrigin };
        Sudo sudo = new Sudo(settings, _discord, _store, _clock);
        Guid link = sudo.IdentityLink().Value;
        Guid challenge = sudo.Confirm(sudo.IdentityLink().Value).Value;
        switch (action)
        {
            case "enable":
                sudo.Enable();
                break;
            case "drain":
                await sudo.DrainAsync();
                break;
            case "restart":
                sudo = new Sudo(settings, _discord, _store, _clock);
                await sudo.RecoverAsync();
                break;
            case "expire":
                _clock.Advance(300);
                break;
        }

        _clock.Advance(1);
        Assert.That(sudo.Confirm(link).HasValue, Is.False);
        Assert.That(await sudo.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Reads, Is.Zero);
    }
}
