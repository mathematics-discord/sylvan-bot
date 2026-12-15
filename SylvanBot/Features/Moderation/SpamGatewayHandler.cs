using SylvanBot.Features.MessageCache;
using SylvanBot.Gateway;

namespace SylvanBot.Features.Moderation;

public sealed class SpamGatewayHandler(
    DiscordSocketClient discordClient,
    SpamDetector detector,
    SpamSettingsService settings,
    MessageUpdateGatewayAdapter updatePayload,
    IHostApplicationLifetime lifetime,
    IOptions<DiscordOptions> options,
    ILogger logger
) : IDiscordGatewayHandler
{
    private readonly ILogger _logger = logger.ForContext<SpamGatewayHandler>();
    private readonly DiscordOptions _options = options.Value;

    public async Task InitializeAsync(CancellationToken ct)
    {
        await settings.LoadEnabledSettingsAsync(ct);

        discordClient.MessageReceived += HandleMessageReceivedAsync;
        discordClient.MessageUpdated += HandleMessageUpdatedAsync;
    }

    public void Unsubscribe()
    {
        discordClient.MessageReceived -= HandleMessageReceivedAsync;
        discordClient.MessageUpdated -= HandleMessageUpdatedAsync;
    }

    private static bool HasStaffPermissions(GuildPermissions permissions) =>
        permissions.Administrator
        || permissions.ManageGuild
        || permissions.ManageMessages
        || permissions.BanMembers
        || permissions.KickMembers
        || permissions.ModerateMembers;

    private async Task BanAsync(SocketGuild guild, ulong userId, string reason)
    {
        await guild.AddBanAsync(
            userId: userId,
            pruneDays: _options.ImageBurstSpamHistoryPruneDays,
            reason: reason,
            new RequestOptions { CancelToken = lifetime.ApplicationStopping });

        _logger.Warning("Banned user {UserId}: {Reason}", userId, reason);
    }

    private async Task HandleMessageUpdatedAsync(Cacheable<IMessage, ulong> before, SocketMessage after, ISocketMessageChannel channel)
    {
        try
        {
            if (updatePayload.Current is not { HasValue: true, Value: var update }
                || update.MessageId != after.Id || update.ChannelId != channel.Id
                || update.EditedAtUtc is not { HasValue: true, Value: DateTimeOffset editedAt })
                return;

            if (EligibleMember(after) is not { } member
                || settings.Current(member.Guild.Id) is not { HasValue: true, Value: var options })
                return;

            if (detector.ObserveEdit(member.Guild.Id, member.Id, after.Id, editedAt, options))
                await BanAsync(member.Guild, member.Id,
                    $"Permanent, Automatic rapid-edit spam detection: {options.EditedMessageCount} distinct messages in {options.EditWindowSeconds} seconds.");
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed processing rapid-edit detection for message {MessageId}", after.Id);
        }
    }

    private async Task HandleMessageReceivedAsync(SocketMessage message)
    {
        try
        {
            if (EligibleMember(message) is not { } member
                || settings.Current(member.Guild.Id) is not { HasValue: true, Value: var options }
                || message.Attachments.Count < options.RequiredAttachmentCount)
                return;

            if (detector.ObserveAttachments(member.Guild.Id, member.Id, message.Channel.Id, message.Timestamp, options))
                await BanAsync(member.Guild, member.Id,
                    $"Permanent, Automatic image-burst spam detection: {options.DistinctChannelThreshold}+ channels with " +
                    $"{options.RequiredAttachmentCount}+ attachments in {options.Window} seconds.");
        }
        catch (Exception ex)
        {
            _logger.Error(exception: ex, "Failed processing image-burst spam detection for message {MessageId}", propertyValue: message.Id);
        }
    }

    private bool IsExempt(SocketGuildUser user)
    {
        return _options.ImageBurstSpamAllowlistedUserIds.Contains(user.Id)
               || user.Roles
                   .Any(role => _options.ImageBurstSpamAllowlistedRoleIds.Contains(role.Id))
               || HasStaffPermissions(user.GuildPermissions);
    }

    private SocketGuildUser? EligibleMember(SocketMessage message)
    {
        if (message is not SocketUserMessage { Source: MessageSource.User, Channel: SocketTextChannel }
            || message.Author is not SocketGuildUser member || IsExempt(member))
            return null;

        return member;
    }
}
