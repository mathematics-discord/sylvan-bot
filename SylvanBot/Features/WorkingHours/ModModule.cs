using SylvanBot.Interactions;

namespace SylvanBot.Features.WorkingHours;

[Group("mod", "Manage your moderator ping role")]
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
[DefaultMemberPermissions(GuildPermission.ModerateMembers)]
[RequireUserPermission(GuildPermission.ModerateMembers)]
public sealed class ModModule(WorkingHoursSchedules schedules, IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("on", "Give yourself the configured moderator ping role")]
    public Task OnAsync() => SetRoleAsync(add: true);

    [SlashCommand("off", "Remove your moderator ping role")]
    public Task OffAsync() => SetRoleAsync(add: false);

    private async Task SetRoleAsync(bool add)
    {
        await DeferAsync(ephemeral: true);
        var reply = await schedules.SetPingRoleAsync(Context.Guild, (IGuildUser)Context.User, add, lifetime.ApplicationStopping);
        await WorkingHoursReply.SendAsync(Context.Interaction, reply);
    }
}