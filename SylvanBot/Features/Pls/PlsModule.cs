using SylvanBot.Interactions;

namespace SylvanBot.Features.Pls;

[DefaultMemberPermissions(GuildPermission.BanMembers)]
[RequireUserPermission(GuildPermission.BanMembers)]
[CommandContextType(InteractionContextType.Guild)]
public sealed class PlsModule : SlashCommandBase
{
    [SlashCommand("pls", "Post a link to request a Sylvan feature.")]
    public Task PlsAsync([Summary("user", "The user to ping.")] IUser? user = null)
    {
        string mention = user is null ? string.Empty : $"{user.Mention}";

        return RespondAsync(
            $"pls {mention} [click here](<https://github.com/mathematics-discord/sylvan-bot/issues/new?template=feature_request.md>) pls. pls click.",
            allowedMentions: new AllowedMentions(AllowedMentionTypes.Users));
    }
}