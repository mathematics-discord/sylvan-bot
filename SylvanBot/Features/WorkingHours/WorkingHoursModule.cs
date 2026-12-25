using SylvanBot.Interactions;

namespace SylvanBot.Features.WorkingHours;

[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
[DefaultMemberPermissions(GuildPermission.ModerateMembers)]
[RequireUserPermission(GuildPermission.ModerateMembers)]
public sealed class WorkingHoursModule(WorkingHoursSchedules coordinator, IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("working-hours", "Set your recurring daily Working Hours")]
    public async Task SetWorkingHoursAsync(
        bool enable,
        string? start = null,
        string? end = null,
        [Autocomplete(typeof(WorkingHoursTimezoneAutocomplete))]
        string? timezone = null)
    {
        await DeferAsync(ephemeral: true);

        string result = await coordinator.SetScheduleAsync(
            Context.Guild.Id,
            Context.User.Id,
            Context.User.Username,
            enable,
            start,
            end,
            timezone,
            lifetime.ApplicationStopping);

        await WorkingHoursReply.SendAsync(Context.Interaction, result);
    }
}