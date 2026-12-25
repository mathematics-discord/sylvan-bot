using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using Discord.Net;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Announcements;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Gateway;

namespace SylvanBot.Features.Announcements;

public sealed class AnnouncementRuntime(DiscordSocketClient client, IDbContextFactory<BotDbContext> contexts, ILogger logger)
    : BackgroundService, IDiscordGatewayHandler
{
    public const string SubscribeId = "announcements:subscribe";
    public const string UnsubscribeId = "announcements:unsubscribe";

    private readonly ConcurrentDictionary<ulong, ulong> _channels = new ConcurrentDictionary<ulong, ulong>();
    private readonly ConcurrentDictionary<ulong, SemaphoreSlim> _gates = new ConcurrentDictionary<ulong, SemaphoreSlim>();
    private readonly ConcurrentDictionary<ulong, byte> _pending = new ConcurrentDictionary<ulong, byte>();
    private readonly Channel<ulong> _work = Channel.CreateUnbounded<ulong>(new UnboundedChannelOptions { SingleReader = true });

    public async Task InitializeAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        AnnouncementSettings[] settings = await db.AnnouncementSettings
            .AsNoTracking()
            .ToArrayAsync(ct);

        foreach (AnnouncementSettings row in settings)
            _channels[row.ChannelId] = row.GuildId;

        client.Ready += ReadyAsync;
        client.GuildAvailable += AvailableAsync;
        client.MessageReceived += ReceivedAsync;
        client.MessageDeleted += DeletedAsync;
    }

    public void Unsubscribe()
    {
        client.Ready -= ReadyAsync;
        client.GuildAvailable -= AvailableAsync;
        client.MessageReceived -= ReceivedAsync;
        client.MessageDeleted -= DeletedAsync;
        _work.Writer.TryComplete();
    }

    /// <summary>Saves the announcement destination and maintains the subscription role and buttons under the announcement gate.</summary>
    /// <param name="guild">Guild whose subscribers are retained.</param>
    /// <param name="channel">Chosen text or announcement channel in that guild.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>ID of the subscription role.</returns>
    public async Task<ulong> ConfigureAsync(SocketGuild guild, ITextChannel channel, CancellationToken ct)
    {
        SemaphoreSlim gate = Gate(guild.Id);
        await gate.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

            AnnouncementSettings? settings = await db.AnnouncementSettings.FindAsync([guild.Id], ct);

            if (settings is null)
            {
                settings = new AnnouncementSettings { GuildId = guild.Id };
                db.AnnouncementSettings.Add(settings);
            }

            RequestOptions options = new RequestOptions { CancelToken = ct, AuditLogReason = "Configure announcements" };
            IRole? role = guild.GetRole(settings.RoleId);

            if (role is null)
            {
                role = await guild.CreateRoleAsync(
                    "📯",
                    GuildPermissions.None,
                    isHoisted: false,
                    isMentionable: false,
                    options: options);

                settings.RoleId = role.Id;
            }
            else

                await role.ModifyAsync(
                    properties =>
                    {
                        properties.Name = "📯";
                        properties.Hoist = false;
                        properties.Mentionable = false;
                    },
                    options);


            ulong previousChannelId = settings.ChannelId;
            ulong previousMessageId = settings.MessageId;
            bool moved = previousChannelId != channel.Id;
            settings.ChannelId = channel.Id;

            if (moved)
                settings.MessageId = 0;

            await db.SaveChangesAsync(ct);

            _channels.TryRemove(previousChannelId, out _);
            _channels[channel.Id] = guild.Id;

            await MaintainMessageAsync(db, settings, channel, ct);

            if (!moved || previousMessageId == 0)
                return settings.RoleId;

            ITextChannel? previousChannel = await client.Rest.GetChannelAsync(previousChannelId, options) as ITextChannel;

            if (previousChannel is not null)
                await DeleteSubscriptionAsync(previousChannel, previousMessageId, ct);

            return settings.RoleId;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<string> PublishAsync(SocketGuild guild, string title, string body, CancellationToken ct)
    {
        if (title.Length > 100 || body.Length > 3850 || string.IsNullOrWhiteSpace(body))
            throw new BotCommandException("Enter a title of up to 100 characters and a body of up to 3,850 characters.");

        title = title.TrimStart().TrimStart('#').TrimStart();

        if (string.IsNullOrWhiteSpace(title) || title.Contains('\n') || title.Contains('\r'))
            throw new BotCommandException("Enter a non-empty, single-line title after removing its heading marks.");

        SemaphoreSlim gate = Gate(guild.Id);
        await gate.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            AnnouncementSettings settings = await SettingsAsync(db, guild.Id, ct);
            RequestOptions options = new RequestOptions { CancelToken = ct };

            ITextChannel channel = await client.Rest.GetChannelAsync(settings.ChannelId, options) as ITextChannel
                ?? throw new BotCommandException(
                    "The announcements channel is missing. Ask an administrator to configure it again.");

            MessageComponent components = new ComponentBuilderV2()
                .WithTextDisplay($"## <@&{settings.RoleId}> — {title}\n{body}")
                .Build();

            IUserMessage message = await channel.SendMessageAsync(
                options: options,
                allowedMentions: new AllowedMentions { RoleIds = new List<ulong> { settings.RoleId } },
                components: components,
                flags: MessageFlags.ComponentsV2);

            string confirmation = $"Announcement sent: https://discord.com/channels/{guild.Id}/{channel.Id}/{message.Id}";

            try
            {
                await MaintainMessageAsync(db, settings, channel, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.Error(
                    exception,
                    "Announcement sent but subscription message maintenance failed in guild {GuildId}, channel {ChannelId}",
                    guild.Id,
                    channel.Id);

                Queue(guild.Id);
                return confirmation + "\nThe subscription message could not be moved; the bot will check it again.";
            }

            return confirmation;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SetSubscriptionAsync(SocketMessageComponent component, bool subscribe, CancellationToken ct)
    {
        if (component.User is not SocketGuildUser member)
            throw new BotCommandException("Use the subscription buttons in the server's announcements channel.");

        SocketGuild guild = member.Guild;
        SemaphoreSlim gate = Gate(guild.Id);
        await gate.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            AnnouncementSettings settings = await SettingsAsync(db, guild.Id, ct);

            bool currentMessage = component.Channel.Id == settings.ChannelId
                && component.Message.Id == settings.MessageId
                && IsSubscriptionMessage(component.Message);

            if (!currentMessage)
                throw new BotCommandException("Use the current subscription buttons at the bottom of the announcements channel.");

            RequestOptions options = new RequestOptions { CancelToken = ct, AuditLogReason = "Member changed announcement subscription" };

            if (subscribe)

                await member.AddRoleAsync(settings.RoleId, options);

            else

                await member.RemoveRoleAsync(settings.RoleId, options);
        }
        finally
        {
            gate.Release();
        }
    }

    public override void Dispose()
    {
        base.Dispose();

        foreach (SemaphoreSlim gate in _gates.Values)
            gate.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (ulong guildId in _work.Reader.ReadAllAsync(stoppingToken))
        {
            _pending.TryRemove(guildId, out _);
            SemaphoreSlim gate = Gate(guildId);
            await gate.WaitAsync(stoppingToken);

            try
            {
                SocketGuild? guild = client.GetGuild(guildId);

                if (((IGuild)guild)?.Available != true)
                    continue;

                await using BotDbContext db = await contexts.CreateDbContextAsync(stoppingToken);
                AnnouncementSettings settings = await SettingsAsync(db, guildId, stoppingToken);
                RequestOptions options = new RequestOptions { CancelToken = stoppingToken };

                if (await client.Rest.GetChannelAsync(settings.ChannelId, options) is not ITextChannel channel)
                    throw new BotCommandException("The configured announcements channel is missing.");

                await MaintainMessageAsync(db, settings, channel, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.Error(exception, "Announcement subscription message maintenance failed in guild {GuildId}", guildId);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private static async Task<AnnouncementSettings> SettingsAsync(BotDbContext db, ulong guildId, CancellationToken ct) =>
        await db.AnnouncementSettings.FindAsync([guildId], ct)
        ?? throw new BotCommandException("Ask an administrator to run /config announcements first.");

    private async Task MaintainMessageAsync(BotDbContext db, AnnouncementSettings settings, ITextChannel channel, CancellationToken ct)
    {
        RequestOptions options = new RequestOptions { CancelToken = ct };

        if (channel is SocketTextChannel)

            channel = await client.Rest.GetChannelAsync(channel.Id, options) as ITextChannel
                ?? throw new BotCommandException("The announcements channel is unavailable.");


        IEnumerable<IMessage> latest = await channel.GetMessagesAsync(limit: 1, options: options)
            .FlattenAsync();

        bool alreadyLast = latest.Any(message => message.Id == settings.MessageId && IsSubscriptionMessage(message));

        if (alreadyLast)
            return;

        ActionRowBuilder buttons = new ActionRowBuilder()
            .WithButton("Subscribe", SubscribeId)
            .WithButton("Unsubscribe", UnsubscribeId, ButtonStyle.Secondary);

        MessageComponent components = new ComponentBuilderV2()
            .WithTextDisplay("Subscribe to receive announcement notifications.")
            .WithActionRow(buttons)
            .Build();

        IUserMessage message = await channel.SendMessageAsync(
            options: options,
            allowedMentions: AllowedMentions.None,
            components: components,
            flags: MessageFlags.ComponentsV2);

        ulong previousMessageId = settings.MessageId;
        settings.MessageId = message.Id;
        await db.SaveChangesAsync(ct);

        if (previousMessageId != 0)
            await DeleteSubscriptionAsync(channel, previousMessageId, ct);
    }

    private async Task DeleteSubscriptionAsync(ITextChannel channel, ulong messageId, CancellationToken ct)
    {
        RequestOptions options = new RequestOptions { CancelToken = ct };

        try
        {
            await channel.DeleteMessageAsync(messageId, options);
        }
        catch (HttpException exception) when (exception.HttpCode == HttpStatusCode.NotFound)
        {
            // A moderator may already have removed the previous subscription message.
        }
    }

    private bool IsSubscriptionMessage(IMessage message)
    {
        if (message.Author.Id != client.CurrentUser.Id || message is not IUserMessage userMessage)
            return false;

        IEnumerable<ButtonComponent> buttons = userMessage.Components
            .OfType<ActionRowComponent>()
            .SelectMany(row => row.Components)
            .OfType<ButtonComponent>();

        return buttons.Any(button => button.CustomId is SubscribeId or UnsubscribeId);
    }

    private SemaphoreSlim Gate(ulong guildId) => _gates.GetOrAdd(guildId, _ => new SemaphoreSlim(initialCount: 1, maxCount: 1));

    private void Queue(ulong guildId)
    {
        if (_pending.TryAdd(guildId, value: 0))
            _work.Writer.TryWrite(guildId);
    }

    private Task ReadyAsync()
    {
        foreach (ulong guildId in _channels.Values)
            Queue(guildId);

        return Task.CompletedTask;
    }

    private Task AvailableAsync(SocketGuild guild)
    {
        if (_channels.Values.Contains(guild.Id))
            Queue(guild.Id);

        return Task.CompletedTask;
    }

    private Task ReceivedAsync(SocketMessage message)
    {
        if (_channels.TryGetValue(message.Channel.Id, out ulong guildId) && !IsSubscriptionMessage(message))
            Queue(guildId);

        return Task.CompletedTask;
    }

    private Task DeletedAsync(Cacheable<IMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel)
    {
        if (_channels.TryGetValue(channel.Id, out ulong guildId))
            Queue(guildId);

        return Task.CompletedTask;
    }
}