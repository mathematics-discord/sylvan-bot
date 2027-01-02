using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Discord.Net;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Gateway;

namespace SylvanBot.Features.Tickets;

public sealed class TicketReviewSummary(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contexts,
    IOptions<DiscordOptions> discordOptions,
    ILogger logger)
{
    internal const string ReviewButtonId = "ticket:review-start";
    private const string Heading = "## Tickets awaiting approval";

    private readonly ConcurrentDictionary<ulong, byte> _dirty = new ConcurrentDictionary<ulong, byte>();
    private DateTimeOffset _reconcileAfter;

    // Older tickets can stay in history without attributing an approval.
    internal ulong[] ReviewExemptAuditIds => discordOptions.Value.ReviewExemptAuditIds;

    public void MarkDirty(ulong guildId) => _dirty[guildId] = 0;

    public async Task RefreshAsync(CancellationToken token)
    {
        bool reconcile = DateTimeOffset.UtcNow >= _reconcileAfter;

        if (reconcile)
            _reconcileAfter = DateTimeOffset.UtcNow.AddMinutes(5);

        ulong after = 0;

        while (true)
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(token);

            List<TicketConfiguration> configurations = await db.TicketConfigurations
                .Where(config => config.GuildId > after
                    && ((config.Enabled && config.DestinationChannelId != null)
                        || config.ReviewSummaryMessageId != null))
                .OrderBy(config => config.GuildId)
                .Take(100)
                .ToListAsync(token);

            if (configurations.Count == 0)
                return;

            foreach (TicketConfiguration config in configurations)
            {
                bool dirty = _dirty.TryRemove(config.GuildId, out _);

                if (!reconcile && !dirty)
                    continue;

                try
                {
                    await RefreshGuildAsync(db, config, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    MarkDirty(config.GuildId);

                    logger.Warning(exception, "Ticket review summary could not be updated in guild {GuildId}", config.GuildId);
                    db.Entry(config).State = EntityState.Detached;
                }
            }

            after = configurations[^1].GuildId;
        }
    }

    internal static string ReviewLine(Ticket ticket, DotNext.Optional<TicketMessage> published)
    {
        string label = $"#{ticket.Number}";

        if (published.TryGet(out TicketMessage? target))
            label = $"[{label}]({TicketPresentation.Link(ticket.GuildId, target.ChannelId, target.MessageId)})";

        return $"- {label} - {TicketPresentation.ActionDescription(ticket)}";
    }

    private static string? SummaryText(IUserMessage message) => message.Components
        .OfType<ContainerComponent>()
        .SelectMany(container => container.Components)
        .OfType<TextDisplayComponent>()
        .FirstOrDefault()
        ?.Content;

    private async Task<string> DescribeAsync(BotDbContext db, TicketConfiguration config, CancellationToken token)
    {
        IQueryable<Ticket> pending = TicketCoordinator.AwaitingApproval(
            db.Tickets.AsNoTracking(),
            config.GuildId,
            ReviewExemptAuditIds);
        int count = await pending.CountAsync(token);

        StringBuilder text = new StringBuilder(Heading)
            .AppendLine()
            .AppendLine(count == 0 ? "No tickets are awaiting approval." : $"**{count}** tickets awaiting approval.");

        int shown = 0;

        await foreach (Ticket ticket in pending.OrderBy(ticket => ticket.Number).AsAsyncEnumerable().WithCancellation(token))
        {
            TicketPublication? publication = ticket.Publications.FirstOrDefault(copy => copy.Current && !copy.Removed);

            DotNext.Optional<TicketMessage> published = publication is null
                ? DotNext.Optional<TicketMessage>.None
                : publication.Message();

            string line = ReviewLine(ticket, published);

            if (text.Length + line.Length + 1 > 3950)
                break;

            text.AppendLine(line);
            shown++;
        }

        if (shown < count)
            text.Append(CultureInfo.InvariantCulture, $"…and {count - shown} more.");

        return text.ToString().TrimEnd();
    }

    private async Task RefreshGuildAsync(BotDbContext db, TicketConfiguration config, CancellationToken token)
    {
        ulong? destination = config.Enabled ? config.DestinationChannelId : null;
        RequestOptions options = TicketBoundary.Options(token);
        IGuild guild = (IGuild?)client.GetGuild(config.GuildId) ?? await client.Rest.GetGuildAsync(config.GuildId, options);

        if (config.ReviewSummaryChannelId is { } previous && previous != destination)
        {
            ITextChannel? oldChannel = await guild.GetTextChannelAsync(previous, options: options);

            if (oldChannel is not null && config.ReviewSummaryMessageId is { } oldMessage)
                await DeleteAsync(oldChannel, oldMessage, token);

            config.ReviewSummaryChannelId = null;
            config.ReviewSummaryMessageId = null;
            await db.SaveChangesAsync(token);
        }

        if (destination is not { } channelId)
            return;


        ITextChannel channel = await guild.GetTextChannelAsync(channelId, options: options)
            ?? throw new InvalidOperationException("The tickets channel is unavailable.");

        IUserMessage? summary = await FindSummaryAtBottomAsync(channel, config.ReviewSummaryMessageId, token);
        string text = await DescribeAsync(db, config, token);

        ActionRowBuilder row = new ActionRowBuilder()
            .WithButton("Review tickets", ReviewButtonId);

        ContainerBuilder container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder().WithContent(text))
            .WithActionRow(row);

        MessageComponent components = new ComponentBuilderV2(container).Build();

        if (summary is null)

            summary = await channel.SendMessageAsync(
                options: options,
                allowedMentions: AllowedMentions.None,
                components: components,
                flags: MessageFlags.ComponentsV2);

        else if (!string.Equals(SummaryText(summary), text, StringComparison.Ordinal))

            await summary.ModifyAsync(
                properties =>
                {
                    properties.Components = components;
                    properties.AllowedMentions = AllowedMentions.None;
                },
                options);


        config.ReviewSummaryChannelId = channelId;
        config.ReviewSummaryMessageId = summary.Id;
        await db.SaveChangesAsync(token);
    }

    private async Task<IUserMessage?> FindSummaryAtBottomAsync(IMessageChannel channel, ulong? storedId, CancellationToken token)
    {
        if (storedId is not { } id)
            return null;

        IEnumerable<IMessage> recent = await channel.GetMessagesAsync(limit: 1, options: TicketBoundary.Options(token))
            .FlattenAsync();

        if (recent.FirstOrDefault() is IUserMessage latest && latest.Id == id)
            return latest;

        await DeleteAsync(channel, id, token);
        return null;
    }

    private async Task DeleteAsync(IMessageChannel channel, ulong messageId, CancellationToken token)
    {
        try
        {
            await channel.DeleteMessageAsync(messageId, TicketBoundary.Options(token));
        }
        catch (HttpException exception) when (exception.DiscordCode == DiscordErrorCode.UnknownMessage)
        {
            // A moderator may already have deleted the summary.
        }
    }
}