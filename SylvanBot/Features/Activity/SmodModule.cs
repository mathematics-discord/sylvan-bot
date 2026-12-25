using System.Globalization;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Activity;

[Group("smod", "Senior Moderator commands.")]
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
[DefaultMemberPermissions(GuildPermission.ViewAuditLog)]
[RequireUserPermission(GuildPermission.ViewAuditLog)]
public sealed class SmodModule : SlashCommandBase
{
    [Group("activity", "View and set activity XP.")]
    [RequireUserPermission(GuildPermission.ViewAuditLog)]
    public sealed class ActivityCommands(ActivityService activity, IHostApplicationLifetime lifetime) : SlashCommandBase
    {
        [SlashCommand("view", "Show a user's activity XP.")]
        public async Task ViewAsync(IUser user, bool ephemeral = true)
        {
            await DeferAsync(ephemeral);
            await ShowScoreAsync(user);
        }

        [SlashCommand("set", "Set a user's activity XP.")]
        public async Task SetAsync(IUser user, long value, bool ephemeral = true)
        {
            if (value < 0)
            {
                await RespondAsync("Please set a value ∈ ℕ ∪ {0}.", ephemeral: true);
                return;
            }

            await DeferAsync(ephemeral);

            try
            {
                await activity.SetScoreAsync(Context.Guild, user.Id, value, lifetime.ApplicationStopping);
            }
            catch (BotCommandException ex)
            {
                await ModifyOriginalResponseAsync(properties => properties.Content = ex.Message);
                return;
            }

            await ShowScoreAsync(user);
        }

        private async Task ShowScoreAsync(IUser user)
        {
            decimal xp = await activity.GetScoreAsync(Context.Guild.Id, user.Id, lifetime.ApplicationStopping);

            await ModifyOriginalResponseAsync(properties =>
            {
                properties.Content = $"<@{user.Id}> | `{user.Id}` ({user.Username}) | {
                    xp.ToString("0.############################", CultureInfo.InvariantCulture)} ★";

                properties.AllowedMentions = AllowedMentions.None;
            });
        }
    }
}