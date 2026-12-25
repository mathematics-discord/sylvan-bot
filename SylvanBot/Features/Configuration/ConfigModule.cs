using SylvanBot.Application.Features.Crabs;
using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Features.Announcements;
using SylvanBot.Features.RoleReactions;
using SylvanBot.Features.SylvanMail;
using SylvanBot.Features.Tickets;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Configuration;

/// <summary>Administrator commands for configuring the invoking guild.</summary>
/// <param name="configuration">Configures private mail.</param>
/// <param name="mailForum">Validates the private forum and status tags.</param>
/// <param name="mailRuntime">Serialises mailbox operations.</param>
/// <param name="roleReactions">Maintains role reactions.</param>
/// <param name="announcements">Coordinates announcement subscriptions.</param>
/// <param name="crabs">Saves Navy destinations under the game writer.</param>
/// <param name="lifetime">Signals shutdown to outstanding requests.</param>
/// <param name="ticketCoordinator">Coordinates ticket configuration changes.</param>
/// <param name="ticketWorker">Schedules ticket maintenance.</param>
[Group("config", "Administrator-only bot configuration")]
[CommandContextType(InteractionContextType.Guild)]
[DefaultMemberPermissions(GuildPermission.Administrator)]
[RequireUserPermission(GuildPermission.Administrator)]
public sealed partial class ConfigModule(
    MailConfiguration configuration,
    MailForum mailForum,
    MailRuntime mailRuntime,
    RoleReactionConfiguration roleReactions,
    AnnouncementRuntime announcements,
    CrabGame crabs,
    IHostApplicationLifetime lifetime,
    TicketCoordinator ticketCoordinator,
    TicketWorker ticketWorker
) : SlashCommandBase
{
    /// <summary>Saves distinct local text channels and privately confirms the configuration before background publication.</summary>
    /// <param name="channel">Gameplay channel for calls.</param>
    /// <param name="leaderboard">Channel for the boards and Gazette.</param>
    [SlashCommand("crabs2", "Choose separate gameplay and leaderboard channels for the Navy")]
    public async Task CrabsAsync(
        [ChannelTypes(ChannelType.Text)]
        ITextChannel channel,
        [ChannelTypes(ChannelType.Text)]
        ITextChannel leaderboard)
    {
        await DeferAsync(ephemeral: true);

        if (!IsLocalTextChannel(channel) || !IsLocalTextChannel(leaderboard))
            throw new BotCommandException("Choose two text channels in this server.");

        CrabSetup result = await crabs.ConfigureAsync(Context.Guild.Id, channel.Id, leaderboard.Id, lifetime.ApplicationStopping);

        string reply = result == CrabSetup.Configured
            ? $"Saved <#{channel.Id}> for play and <#{leaderboard.Id}> for the boards. Publication is scheduled."
            : "Choose separate gameplay and leaderboard channels.";

        await ModifyOriginalResponseAsync(message =>
        {
            message.Content = reply;
            message.AllowedMentions = AllowedMentions.None;
        });

        bool IsLocalTextChannel(ITextChannel destination) =>
            destination.GuildId == Context.Guild.Id && destination.GetChannelType() == ChannelType.Text;
    }

    [SlashCommand("sylvanmail", "Configure the private ModMail forum, notification role and closing delay")]
    public async Task SylvanMailAsync(
        [Summary("enable", "The private forum for ModMail")] [ChannelTypes(ChannelType.Forum)]
        IChannel? enable = null,
        [Summary("role", "The role to ping when a post is created or becomes Unread")]
        IRole? role = null,
        [Summary("close-after", "Hours to wait after resolving a post")]
        [Choice("6 hours", value: 6)]
        [Choice("12 hours", value: 12)]
        [Choice("24 hours", value: 24)]
        [Choice("36 hours", value: 36)]
        [Choice("48 hours", value: 48)]
        [Choice("72 hours", value: 72)]
        int? closeAfter = null)
    {
        await DeferAsync(ephemeral: true);

        if (role is not null && role.Guild.Id != Context.Guild.Id)
            throw new BotCommandException("Choose a ping role from this guild. No settings changed.");

        CancellationToken ct = lifetime.ApplicationStopping;
        using MailboxLease mailbox = await mailRuntime.EnterAsync(ct);

        if (enable is not null)
            await mailForum.ValidateDestinationAsync(Context.Guild.Id, enable.Id, ct);

        SylvanMailSettings settings = await configuration.ConfigureAsync(
            Context.Guild.Id,
            enable is null ? default : new DotNext.Optional<ulong>(enable.Id),
            role is null ? default : new DotNext.Optional<ulong>(role.Id),
            closeAfter is null ? default : new DotNext.Optional<int>(closeAfter.Value),
            ct);

        await ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = $"ModMail uses <#{settings.ForumId}> and notifies <@&{settings.RoleId}>. Newly resolved posts close after {
                settings.CloseAfterHours} hours.";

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

        string response = (action, roleMention) switch
        {
            (RoleReactionAction.Add, { } targetRole) => await roleReactions.AddAsync(
                Context.Guild,
                administrator,
                messageLink,
                targetRole.Id,
                emoji,
                lifetime.ApplicationStopping),
            (RoleReactionAction.Remove, _) => await roleReactions.RemoveAsync(
                Context.Guild,
                messageLink,
                emoji,
                lifetime.ApplicationStopping),
            _ => throw new BotCommandException("Choose add or remove."),
        };

        await ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = response;
            properties.AllowedMentions = AllowedMentions.None;
        });
    }
}