using DotNext;

namespace Sentry;

internal sealed record Member(ulong Id, string Name, long JoinedUtcTicks, bool Human, ulong[] Roles);
internal sealed record GuildRole(ulong Id, string Name, ulong Permissions, bool Managed, int Position);

internal sealed record RoleCheck(
    ulong GuildId,
    string GuildName,
    Optional<Member> Member,
    Optional<GuildRole> Role,
    int BotPosition,
    ulong BotPermissions)
{
    internal bool CanManage(Settings settings, ulong roleId)
    {
        if (!Role.TryGet(out GuildRole? target) || target.Id != roleId || settings.Reserved(roleId))
            return false;

        bool manageRoles = (BotPermissions & (Settings.ManageRoles | Settings.Administrator)) != 0;
        return GuildId == settings.GuildId && manageRoles && !target.Managed && target.Position > 0 && target.Position < BotPosition;
    }

    internal bool Eligible(Settings settings, Capability capability, ulong userId)
    {
        if (!CanManage(settings, capability.RoleId) || !Member.TryGet(out Member? member))
            return false;

        return member.Id == userId && member.Human && capability.Eligible(member.Roles)
            && Role.Value.Permissions == capability.Permissions && (BotPermissions & Settings.Administrator) == 0;
    }

    internal bool CanGrant(Settings settings, Capability capability, ulong userId) =>
        Eligible(settings, capability, userId) && !Member.Value.Roles.Contains(capability.RoleId);

    internal bool MayKeep(Settings settings, Duty duty)
    {
        if (!settings.Find(duty.Capability).TryGet(out Capability? capability) || !settings.Mapping(duty.UserId).TryGet(out Identity? identity))
            return false;

        return capability.RoleId == duty.RoleId && capability.Permissions == duty.Permissions
            && Duty.Fingerprint(identity.Subject) == duty.SubjectHash
            && Eligible(settings, capability, duty.UserId) && Member.Value.JoinedUtcTicks == duty.JoinedUtcTicks;
    }
}

internal enum AddResult { Granted, Rejected, Uncertain }

internal interface IDiscordRoles
{
    Task<RoleCheck> InspectAsync(ulong userId, ulong roleId);
    Task<AddResult> AddAsync(Duty duty);
    Task RemoveAsync(Duty duty);
    Task AlertAsync(Duty duty);
}

internal sealed class RateLimited(TimeSpan delay) : Exception
{
    internal TimeSpan Delay { get; } = delay;
}