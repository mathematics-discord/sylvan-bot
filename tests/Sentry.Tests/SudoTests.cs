using DotNext;
using NUnit.Framework;

namespace Sentry.Tests;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed partial class SudoTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1000);
    private static readonly Identity Account = new Identity(10, PocketId.Issuer, "staging-subject");
    private static readonly Capability First = new Capability("first", 20, 0, [30, 31], 90);
    private static readonly Capability Second = new Capability("second", 21, 0, [31], 10);
    private static readonly Settings Config = new Settings(1, 2, 3, [40], Settings.StagingOrigin, "127.0.0.1", "staging", [First, Second])
    {
        Identities = [Account],
    };

    private static readonly Passkey Valid = new Passkey(PocketId.Issuer, Account.Subject, ["phr"], 1001);

    private readonly Clock _clock = new Clock();
    private readonly Store _store = new Store();
    private readonly Discord _discord = new Discord();
    private Sudo _sudo = null!;

    [SetUp]
    public void SetUp()
    {
        _sudo = new Sudo(Config, _discord, _store, _clock);
        _sudo.Enable();
    }

    private async Task<Guid> ChallengeAsync(string key = "first", int minutes = 1)
    {
        Guid link = (await _sudo.RequestAsync(10, key, minutes)).Value;
        return _sudo.Confirm(link).Value;
    }

    private async Task ActivateAsync(string key = "first", int minutes = 1)
    {
        Guid challenge = await ChallengeAsync(key, minutes);
        _clock.Advance(1);
        Passkey passkey = Valid with { AuthTime = _clock.GetUtcNow().ToUnixTimeSeconds() };
        Assert.That(await _sudo.CompleteAsync(challenge, passkey), Is.EqualTo(ApprovalResult.Active));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = Start;
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance(double seconds) => _now = _now.AddSeconds(seconds);
    }

    private sealed class Store : IDutyStore
    {
        internal Dictionary<Guid, Duty> Rows { get; } = [];
        internal Task Saving { get; set; } = Task.CompletedTask;
        internal Task Confirming { get; set; } = Task.CompletedTask;

        public Task<List<Duty>> LoadAsync() => Task.FromResult<List<Duty>>([.. Rows.Values]);

        public async Task RecordAsync(Duty duty)
        {
            await Saving;
            Rows.Add(duty.Id, duty);
        }

        public async Task ConfirmAsync(Guid id)
        {
            await Confirming;
            Rows[id] = Rows[id] with { Confirmed = true };
        }

        public Task EndAsync(Guid[] ids)
        {
            foreach (Guid id in ids)
                Rows[id] = Rows[id] with { Ending = true };

            return Task.CompletedTask;
        }

        public Task CompleteAsync(Guid id)
        {
            Rows.Remove(id);
            return Task.CompletedTask;
        }
    }

    private sealed class Discord : IDiscordRoles
    {
        internal Member User { get; set; } = new Member(10, "member", 100, true, [31]);
        internal GuildRole Target { get; set; } = new GuildRole(20, "staging", 0, false, 5);
        internal int BotPosition { get; set; } = 6;
        internal ulong BotPermissions { get; set; } = Settings.ManageRoles;
        internal bool Deleted { get; set; }
        internal bool Left { get; set; }
        internal List<Duty> Adds { get; } = [];
        internal List<Duty> Removes { get; } = [];
        internal List<Duty> Alerts { get; } = [];
        internal int Reads { get; private set; }
        internal Func<ulong, Task> Reading { get; set; } = _ => Task.CompletedTask;
        internal Task<AddResult> Adding { get; set; } = Task.FromResult(AddResult.Granted);
        internal Task Removing { get; set; } = Task.CompletedTask;

        public async Task<RoleCheck> InspectAsync(ulong userId, ulong roleId)
        {
            Reads++;
            await Reading(roleId);
            Optional<GuildRole> role = Deleted ? Optional<GuildRole>.None : Target with { Id = roleId };
            return new RoleCheck(2, "guild", Left ? Optional<Member>.None : User, role, BotPosition, BotPermissions);
        }

        public async Task<AddResult> AddAsync(Duty duty)
        {
            Adds.Add(duty);
            AddResult result = await Adding;
            if (result == AddResult.Granted)
                User = User with { Roles = [.. User.Roles, duty.RoleId] };

            return result;
        }

        public async Task RemoveAsync(Duty duty)
        {
            Removes.Add(duty);
            await Removing;
            ulong[] kept = User.Roles
                .Where(id => id != duty.RoleId)
                .ToArray();
            User = User with { Roles = kept };
        }

        public Task AlertAsync(Duty duty)
        {
            Alerts.Add(duty);
            return Task.CompletedTask;
        }
    }
}