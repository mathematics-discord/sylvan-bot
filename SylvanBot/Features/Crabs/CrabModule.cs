using SylvanBot.Application.Features.Crabs;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Crabs;

[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed class CrabModule(CrabGame game, CrabLeaderboard leaderboard, IHostApplicationLifetime lifetime) : SlashCommandBase
{
    [SlashCommand("crab2", "Call upon the crabs.")]
    [DefaultMemberPermissions(default)] // Zero lets administrators opt channels in through Discord.
    public async Task CallAsync()
    {
        var guildId = Context.Guild.Id;
        var count = await game.CallAsync(guildId, Context.User.Id, lifetime.ApplicationStopping);

        try
        {
            foreach (var text in CrabPresentation.Messages(count))
            {
                if (Context.Interaction.HasResponded)
                    await FollowupAsync(text);
                else
                    await RespondAsync(text);
            }
        }
        finally
        {
            leaderboard.Refresh(guildId);
        }
    }
}
