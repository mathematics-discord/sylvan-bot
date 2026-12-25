using SylvanBot.Application.Features.Crabs;
using SylvanBot.Features.Crabs;
using SylvanBot.Interactions;

namespace SylvanBot.Features.WorkingHours;

/// <summary>Moderator controls for duty roles and clearing public officer names.</summary>
/// <param name="schedules">Maintains moderator duty schedules.</param>
/// <param name="crabs">Clears names under the game writer.</param>
/// <param name="logger">Records the removal result without the removed text.</param>
/// <param name="lifetime">Signals shutdown to outstanding requests.</param>
[Group("mod", "Manage your moderator ping role and remove crab names")]
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
[DefaultMemberPermissions(GuildPermission.ModerateMembers)]
[RequireUserPermission(GuildPermission.ModerateMembers)]
public sealed class ModModule(WorkingHoursSchedules schedules, CrabGame crabs, ILogger logger, IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("on", "Give yourself the configured moderator ping role")]
    public Task OnAsync() => SetRoleAsync(add: true);

    [SlashCommand("off", "Remove your moderator ping role")]
    public Task OffAsync() => SetRoleAsync(add: false);

    /// <summary>
    /// Removes the current name and attribution, frees the slot, and replies privately. Public redaction follows in the
    /// worker.
    /// </summary>
    /// <param name="number">Permanent service number from 1 to 5,000.</param>
    [SlashCommand("crab2", "Remove a crab’s current name and release its naming slot")]
    public async Task RemoveCrabNameAsync([Summary("service_number")] [MinValue(1)] [MaxValue(5000)] int number)
    {
        await DeferAsync(ephemeral: true);
        bool removed = await crabs.ClearNameAsync(Context.Guild.Id, number, lifetime.ApplicationStopping);
        logger.Information("Crab name removal {ServiceNumber} removed {Removed}", number, removed);

        await ModifyOriginalResponseAsync(message =>
        {
            string officer = CrabPresentation.Number(number);
            message.Content = removed ? $"Removed the name of {officer}." : $"{officer} has no name to remove.";
            message.AllowedMentions = AllowedMentions.None;
        });
    }

    private async Task SetRoleAsync(bool add)
    {
        await DeferAsync(ephemeral: true);
        string reply = await schedules.SetPingRoleAsync(Context.Guild, (IGuildUser)Context.User, add, lifetime.ApplicationStopping);
        await WorkingHoursReply.SendAsync(Context.Interaction, reply);
    }
}