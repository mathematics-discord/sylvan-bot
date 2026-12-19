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
        CrabCall call = await game.CallAsync(guildId, Context.User.Id, lifetime.ApplicationStopping);

        var count = call switch
        {
            int crabs => crabs,
            DateTimeOffset retryAt => throw new BotCommandException(CrabPresentation.Cooldown(retryAt)),
        };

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