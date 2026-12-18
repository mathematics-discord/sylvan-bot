using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Features.Announcements;
using SylvanBot.Features.Crabs;
using SylvanBot.Features.RoleReactions;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Configuration;

[Group("config", "Administrator-only bot configuration")]
[CommandContextType(InteractionContextType.Guild)]
[DefaultMemberPermissions(GuildPermission.Administrator)]
[RequireUserPermission(GuildPermission.Administrator)]
public sealed partial class ConfigModule(
    SylvanMailConfiguration workflow,
    RoleReactionConfiguration roleReactions,
    AnnouncementRuntime announcements,
    CrabLeaderboard crabs,
    IHostApplicationLifetime lifetime,
    SylvanBot.Features.Tickets.TicketCoordinator ticketCoordinator,
    SylvanBot.Features.Tickets.TicketWorker ticketWorker
) : SlashCommandBase
{
    [SlashCommand("crabs2", "Set the channel for the crab leaderboard")]
    public async Task CrabsAsync([ChannelTypes(ChannelType.Text)] ITextChannel channel)
    {
        if (channel.GuildId != Context.Guild.Id)
            throw new BotCommandException("Choose a text channel from this server.");

        await DeferAsync(ephemeral: true);
        await crabs.ConfigureAsync(channel, lifetime.ApplicationStopping);
        await FollowupAsync($"Crab leaderboard configured in <#{channel.Id}>.", ephemeral: true);
    }

    [SlashCommand("sylvanmail", "Configure the private ModMail forum, notification role and closing delay")]
    public async Task SylvanMailAsync(
        [Summary("enable", "The private forum for ModMail")] [ChannelTypes(ChannelType.Forum)]
        IChannel? enable = null,
        [Summary("role", "The role to ping for new cases and after an inbound gap of three hours")]
        IRole? role = null,
        [Summary("close-after", "Hours to wait after resolving a post")]
        [Choice("6 hours", 6)]
        [Choice("12 hours", 12)]
        [Choice("24 hours", 24)]
        [Choice("36 hours", 36)]
        [Choice("48 hours", 48)]
        [Choice("72 hours", 72)]
        int? closeAfter = null)
    {
        await DeferAsync(ephemeral: true);

        var invalidForum = enable is not null && (enable is not IForumChannel forum || forum.GuildId != Context.Guild.Id);
        var invalidRole = role is not null && role.Guild.Id != Context.Guild.Id;

        if (invalidForum || invalidRole)
            throw new BotCommandException("Choose a forum and a ping role from this guild. No settings changed.");

        (SylvanMailSettings settings, var tagsReady) = await workflow.ConfigureAsync(
            guildId: Context.Guild.Id,
            forumId: enable is null ? default : new DotNext.Optional<ulong>(enable.Id),
            roleId: role is null ? default : new DotNext.Optional<ulong>(role.Id),
            closeAfterHours: closeAfter is null ? default : new DotNext.Optional<int>(closeAfter.Value),
            ct: lifetime.ApplicationStopping);

        await ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = $"ModMail uses <#{settings.ForumId}> and notifies <@&{settings.RoleId}>. Newly resolved posts close after {settings.CloseAfterHours} hours."
                + (tagsReady ? "" : " Sylvan could not set up the status tags and will retry. Check that the forum has room for all three tags.");

            properties.AllowedMentions = AllowedMentions.None;
        });
    }

    [SlashCommand("rolereact", "Add or remove a message reaction that grants a role")]
    public async Task RoleReactAsync(
        [Summary("action", "Add or remove a reaction role mapping")]
        RoleReactionAction action,
        [Summary("message_link", "A link to a message in this server")]
        string messageLink,
        [Summary("emoji", "One Unicode emoji or custom emoji")]
        string emoji,
        [Summary("role_mention", "Required for add. Roles with staff permissions are forbidden")]
        IRole? roleMention = null)
    {
        if (Context.User is not SocketGuildUser { GuildPermissions.Administrator: true } administrator)
            throw new BotCommandException("Only administrators can use /config.");

        if (action == RoleReactionAction.Add && roleMention is null)
            throw new BotCommandException("Choose a role when adding a reaction role mapping.");

        await DeferAsync(ephemeral: true);

        var response = (action, roleMention) switch
        {
            (RoleReactionAction.Add, { } targetRole) => await roleReactions.AddAsync(
                guild: Context.Guild,
                moderator: administrator,
                messageLink: messageLink,
                roleId: targetRole.Id,
                emoji: emoji,
                ct: lifetime.ApplicationStopping),
            (RoleReactionAction.Remove, _) => await roleReactions.RemoveAsync(
                guild: Context.Guild,
                messageLink: messageLink,
                emoji: emoji,
                ct: lifetime.ApplicationStopping),
            _ => throw new BotCommandException("Choose add or remove."),
        };

        await ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = response;
            properties.AllowedMentions = AllowedMentions.None;
        });
    }
}
