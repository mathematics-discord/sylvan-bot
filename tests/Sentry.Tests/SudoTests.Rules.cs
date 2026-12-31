using DotNext;
using NUnit.Framework;

namespace Sentry.Tests;

public sealed partial class SudoTests
{
    [Test]
    public void EachEnvironmentRequiresItsExactOrigin()
    {
        Settings production = Config with { Origin = "https://sudo.ratgirl.dev" };
        production.Validate(false);
        Assert.Throws<InvalidDataException>(() => production.Validate(true));
        Assert.Throws<InvalidDataException>(() => Config.Validate(false));
        Assert.Throws<InvalidDataException>(() => (production with { Origin = production.Origin + "/" }).Validate(false));
        Assert.Throws<InvalidDataException>(() => (production with { Origin = "https://other.invalid" }).Validate(false));
    }

    [Test]
    public void ValidateConfigurationBeforeUse()
    {
        Config.Validate(true);
        (Config with { Identities = [] }).Validate(true);
        Settings[] invalid =
        [
            Config with { Origin = "http://sudo-staging.ratgirl.dev" },
            Config with { Origin = "https://other.invalid" },
            Config with { Origin = Settings.StagingOrigin + "/path" },
            Config with { ApacheProxy = "0.0.0.0/0" },
            Config with { Identities = [Account, Account with { Subject = "another" }] },
            Config with { Identities = [Account, Account with { DiscordId = 12 }] },
            Config with { Identities = [Account with { Issuer = PocketId.Issuer + "/" }] },
            Config with { Capabilities = [First, Second with { Key = First.Key }] },
            Config with { Capabilities = [First, Second with { RoleId = First.RoleId }] },
            Config with { Capabilities = [First, Second with { RoleId = First.StandingRoles[0] }] },
            Config with { Capabilities = [First with { RoleId = Config.GuildId }] },
            Config with { Capabilities = [First with { RoleId = 40 }] },
            Config with { Capabilities = [First with { Permissions = Settings.Administrator | 16UL }] },
            Config with { Capabilities = [First with { MaximumMinutes = 0 }] },
            Config with { Capabilities = [First with { StandingRoles = [Config.GuildId] }] },
            Config with { Capabilities = [First with { StandingRoles = [] }] },
        ];
        foreach (Settings settings in invalid)
            Assert.Throws<InvalidDataException>(() => settings.Validate(true));
    }

    [Test]
    public void MinutesAreInclusiveAndOnlyOmissionUsesTheCappedDefault()
    {
        Assert.That(First.Duration(Optional<int>.None), Is.EqualTo(60));
        Assert.That(Second.Duration(Optional<int>.None), Is.EqualTo(10));
        Assert.That(First.Duration(1), Is.EqualTo(1));
        Assert.That(First.Duration(90), Is.EqualTo(90));
        Assert.That(First.Duration(-1), Is.Zero);
        Assert.That(First.Duration(0), Is.Zero);
        Assert.That(First.Duration(91), Is.Zero);
    }

    [Test]
    public async Task NoOwnerBypassAndAutocompleteCannotAuthorize()
    {
        Assert.That(_sudo.Choices(3, [31], false, string.Empty), Is.Empty);
        Assert.That(_sudo.Choices(10, [30], false, string.Empty), Is.EqualTo(new[] { "first" }));
        Assert.That(_sudo.Choices(10, [31, 20], false, "fi"), Is.Empty);
        Assert.That((await _sudo.RequestAsync(3, "first", 1)).HasValue, Is.False);
        Assert.That((await _sudo.RequestAsync(10, "missing", 1)).HasValue, Is.False);
        Assert.That((await _sudo.RequestAsync(10, "second", 11)).HasValue, Is.False);
        Assert.That(_discord.Reads, Is.Zero);

        _discord.User = _discord.User with { Roles = [] };
        Assert.That((await _sudo.RequestAsync(10, "first", 1)).HasValue, Is.False);
        Assert.That(_sudo.StatusFor(10), Is.Empty);
    }

    [TestCase("bot")]
    [TestCase("held")]
    [TestCase("left")]
    [TestCase("different-user")]
    [TestCase("ineligible")]
    public async Task BothChecksRequireTheEligibleHumanWithoutTheRole(string change)
    {
        Guid challenge = await ChallengeAsync();
        switch (change)
        {
            case "bot":
                _discord.User = _discord.User with { Human = false };
                break;
            case "held":
                _discord.User = _discord.User with { Roles = [20, 31] };
                break;
            case "left":
                _discord.Left = true;
                break;
            case "different-user":
                _discord.User = _discord.User with { Id = 11 };
                break;
            case "ineligible":
                _discord.User = _discord.User with { Roles = [] };
                break;
        }

        _clock.Advance(2);
        Assert.That(await _sudo.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That((await _sudo.RequestAsync(10, "first", 1)).HasValue, Is.False);
        Assert.That(_store.Rows, Is.Empty);
        Assert.That(_discord.Adds, Is.Empty);
        Assert.That(_discord.Removes, Is.Empty);
    }

    [TestCase(true, 0UL, 6, Settings.ManageRoles, false)]
    [TestCase(false, 16UL, 6, Settings.ManageRoles, false)]
    [TestCase(false, Settings.Administrator, 6, Settings.ManageRoles, false)]
    [TestCase(false, 0UL, 5, Settings.ManageRoles, false)]
    [TestCase(false, 0UL, 6, 0UL, false)]
    [TestCase(false, 0UL, 6, Settings.ManageRoles, true)]
    public async Task BothChecksRequireTheExactManageableRole(bool managed, ulong permissions, int position, ulong botPermissions, bool deleted)
    {
        Guid challenge = await ChallengeAsync();
        _discord.Target = _discord.Target with { Managed = managed, Permissions = permissions };
        _discord.BotPosition = position;
        _discord.BotPermissions = botPermissions;
        _discord.Deleted = deleted;
        _clock.Advance(2);
        Assert.That(await _sudo.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That((await _sudo.RequestAsync(10, "first", 1)).HasValue, Is.False);
        Assert.That(_store.Rows, Is.Empty);
        Assert.That(_discord.Adds, Is.Empty);
    }

    [Test]
    public async Task MemberCannotLeaveAndRejoinDuringApproval()
    {
        Guid challenge = await ChallengeAsync();
        _discord.User = _discord.User with { JoinedUtcTicks = 101 };
        _clock.Advance(2);
        Assert.That(await _sudo.CompleteAsync(challenge, Valid), Is.EqualTo(ApprovalResult.Denied));
        Assert.That(_discord.Adds, Is.Empty);
    }
}
