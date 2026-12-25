using SylvanBot.Application.Features.Automod;
using SylvanBot.Features.Automod;
using SylvanBot.Features.Tickets;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Configuration;

public sealed partial class ConfigModule
{
    [Group("automod", "Configure automod actions and role exemptions")]
    [CommandContextType(InteractionContextType.Guild)]
    [RequireContext(ContextType.Guild)]
    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [RequireUserPermission(GuildPermission.Administrator)]
    public sealed class AutomodConfigModule(
        AutomodManagement automod,
        TicketCoordinator tickets,
        AutomodRuntime runtime,
        IHostApplicationLifetime lifetime) : SlashCommandBase
    {
        [SlashCommand("set", "Enable or disable one automod action, or the shared ticket/Automod system")]
        public async Task SetAsync(
            bool enabled,
            [Summary("action", "Delete, Note, Mute or Ban; omit to enable or disable ticket capture and Automod")]
            AutomodAction? action = null)
        {
            RequireAdministrator();
            await DeferAsync(ephemeral: false);

            DotNext.Optional<AutomodAction> selectedAction = action is { } selected
                ? new DotNext.Optional<AutomodAction>(selected)
                : default;

            if (!selectedAction.HasValue)
            {
                await tickets.ConfigureAsync(Context.Guild.Id, enabled, channelId: null, reminderIntervalSeconds: null, lifetime.ApplicationStopping);

                await AutomodReply.SendAsync(
                    Context.Interaction,
                    $"Ticket capture and Automod {(enabled ? "enabled" : "disabled")}. Existing restrictions continue to expire and renew.",
                    ephemeral: false);

                return;
            }

            bool refreshed = await automod.SetEnabledAsync(Context.Guild.Id, selectedAction, enabled, lifetime.ApplicationStopping);
            string target = selectedAction.HasValue ? selectedAction.Value.ToString() : "all actions";
            string state = enabled ? "enabled" : "disabled";

            string response = $"Automod {target} {state}. Shared system: {(runtime.IsEnabled(Context.Guild.Id) ? "enabled" : "disabled")
            }. Saved rules and exemptions are retained.";

            bool includesStoredOnly = !selectedAction.HasValue || selectedAction.Value == AutomodAction.Note;

            if (enabled && includesStoredOnly)
                response += " Note actions are stored but are not executed yet.";

            await AutomodReply.SendAsync(Context.Interaction, AutomodReply.WithRefreshStatus(response, refreshed), ephemeral: false);
        }

        [SlashCommand("exempt", "Add or remove a role's automod exemption")]
        public async Task ExemptAsync(IRole role, bool enabled)
        {
            RequireAdministrator();

            if (role.Guild.Id != Context.Guild.Id)
                throw new BotCommandException("Choose a role from this guild. No exemptions changed.");

            await DeferAsync(ephemeral: false);
            bool refreshed = await automod.SetExemptAsync(Context.Guild.Id, role.Id, enabled, lifetime.ApplicationStopping);

            string response = enabled
                ? $"Role {role.Id} is exempt from automod."
                : $"Role {role.Id} is not exempt from automod.";

            await AutomodReply.SendAsync(Context.Interaction, AutomodReply.WithRefreshStatus(response, refreshed), ephemeral: false);
        }

        [SlashCommand("show", "Show automod action settings and exempt roles")]
        public async Task ShowAsync()
        {
            RequireAdministrator();
            await DeferAsync(ephemeral: false);
            ImmutableArray<AutomodAction> disabledActions = await automod.ListDisabledActionsAsync(Context.Guild.Id, lifetime.ApplicationStopping);
            ImmutableArray<ulong> ids = await automod.ListExemptRolesAsync(Context.Guild.Id, lifetime.ApplicationStopping);

            IEnumerable<string> statuses = Enum.GetValues<AutomodAction>()
                .Select(action => $"{action}: {(disabledActions.Contains(action) ? "disabled" : "enabled")}");

            IEnumerable<string> rows = ids
                .Select(id => Context.Guild.GetRole(id) is { } role ? $"{role.Name} ({id})" : $"Deleted role ({id})");

            string exemptions = ids.IsEmpty ? "No automod exempt roles in this guild." : "Exempt roles:\n" + string.Join("\n", rows);

            string response = $"Ticket capture and Automod: {(runtime.IsEnabled(Context.Guild.Id) ? "enabled" : "disabled")}\n"
                + string.Join("\n", statuses)
                + "\nNote actions are stored but are not executed yet.\n\n"
                + exemptions;

            await AutomodReply.SendAsync(Context.Interaction, response, ephemeral: false);
        }

        private void RequireAdministrator()
        {
            if (Context.User is not SocketGuildUser { GuildPermissions.Administrator: true })
                throw new BotCommandException("Only administrators can use /config.");
        }
    }
}