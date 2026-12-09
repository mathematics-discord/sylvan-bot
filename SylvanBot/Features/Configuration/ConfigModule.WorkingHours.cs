namespace SylvanBot.Features.Configuration;

using SylvanBot.Features.WorkingHours;
using SylvanBot.Interactions;
using DotNext;
using static SylvanBot.Features.WorkingHours.WorkingConditionsChange;

public sealed partial class ConfigModule
{
    [Group("working-hours", "Administer Working Hours for this guild")]
    [CommandContextType(InteractionContextType.Guild)]
    [RequireContext(ContextType.Guild)]
    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [RequireUserPermission(GuildPermission.Administrator)]
    public sealed class WorkingConditionsModule(
        WorkingHoursConfiguration coordinator,
        WorkingHoursConfigurationView configuration,
        IHostApplicationLifetime lifetime
    ) : SlashCommandBase
    {
        [SlashCommand("show", "Show Working Hours settings and configuration problems")]
        public async Task ShowAsync()
        {
            await DeferAsync(ephemeral: true);
            var message = await configuration.ShowAsync(guildId: Context.Guild.Id, ct: lifetime.ApplicationStopping);

            await WorkingHoursReply.SendAsync(interaction: Context.Interaction, message);
        }

        [SlashCommand("ping-role", "Set the ping role while scheduling is disabled; the old role is left unchanged")]
        public Task PingRoleAsync(IRole role) => UpdateAsync(change: PingRole, role: role);

        [SlashCommand("enable", "Enable scheduling once configuration is complete and valid")]
        public Task EnableAsync() => UpdateAsync(Enable);

        [SlashCommand("disable", "Pause Working Hours schedules for the server")]
        public Task DisableAsync() => UpdateAsync(Disable);

        private async Task UpdateAsync(WorkingConditionsChange change, IRole? role = null)
        {
            await DeferAsync(ephemeral: true);

            if (role is not null && role.Guild.Id != Context.Guild.Id)
            {
                await WorkingHoursReply.SendAsync(interaction: Context.Interaction, "Choose a role from this guild. No settings changed.");
                return;
            }

            var result = await coordinator.UpdateAsync(
                guildId: Context.Guild.Id,
                change: change,
                role is null ? default : new Optional<ulong>(role.Id),
                ct: lifetime.ApplicationStopping);

            await WorkingHoursReply.SendAsync(interaction: Context.Interaction, result);
        }
    }
}