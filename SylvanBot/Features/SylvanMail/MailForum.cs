using Discord.Net;
using Discord.Rest;
using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Application.Features.Tickets;
using static System.Net.HttpStatusCode;
using static System.StringComparison;
using static Discord.DiscordErrorCode;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class MailForum(
    DiscordSocketClient client,
    MailClient mail,
    MailCases cases,
    IHostApplicationLifetime lifetime,
    ILogger logger)
{
    private static readonly string[] StatusTags =
        [nameof(SylvanMailStatus.Unread), nameof(SylvanMailStatus.Unresolved), nameof(SylvanMailStatus.Resolved)];

    private readonly HashSet<SylvanMailStatus> _missingTags = [];

    public async Task<RestForumChannel> PrivateForumAsync(ulong guildId, ulong forumId, CancellationToken ct)
    {
        mail.RequireMainReady();
        RestChannel channel = await client.Rest.GetChannelAsync(forumId, Options(ct));

        if (channel is not RestForumChannel forum || forum.GuildId != guildId || channel is IMediaChannel)
            throw new BotCommandException("The configured target is not an accessible forum in this guild.");

        RequirePrivate(forum);
        return forum;
    }

    internal static (string Text, AllowedMentions Mentions) StaffMention(SylvanMailSettings settings) =>
        settings.RoleId == settings.GuildId
            ? ("@everyone", new AllowedMentions(AllowedMentionTypes.Everyone))
            : ($"<@&{settings.RoleId}>", new AllowedMentions { RoleIds = [settings.RoleId] });

    internal Task ForwardTicketAsync(Ticket ticket, IUserMessage message, CancellationToken ct) =>
        AttemptAsync(
            logger,
            lifetime,
            "ticket forward",
            message.Id,
            async token =>
            {
                if (!(await cases.TicketPostAsync(ticket, token)).TryGet(out (ulong ForumId, ulong ThreadId) post)
                    || post.ThreadId == message.Channel.Id
                    || client.GetGuild(ticket.GuildId)?.GetChannel(post.ForumId) is not IForumChannel forum)
                    return;

                RequirePrivate(forum);
                RequestOptions options = new RequestOptions { CancelToken = token, RetryMode = RetryMode.RetryRatelimit };

                if (await FindPostAsync(ticket.GuildId, forum.Id, post.ThreadId, options) is { } thread)
                {
                    MessageReference forward = new MessageReference(
                        message.Id,
                        message.Channel.Id,
                        ticket.GuildId,
                        referenceType: MessageReferenceType.Forward);

                    await thread.SendMessageAsync(messageReference: forward, allowedMentions: AllowedMentions.None, options: options);
                }
            },
            ct);

    internal async Task ValidateDestinationAsync(ulong guildId, ulong forumId, CancellationToken ct)
    {
        RestForumChannel forum = await PrivateForumAsync(guildId, forumId, ct);

        IEnumerable<string> names = forum.Tags
            .Select(tag => tag.Name);

        string[] missing = StatusTags
            .Except(names, StringComparer.Ordinal)
            .ToArray();

        if (missing.Length > 0)
            throw new BotCommandException($"Create the missing forum tags first: {string.Join(", ", missing)}. No settings changed.");
    }

    internal async Task<RestThreadChannel?> FindPostAsync(ulong guildId, ulong forumId, ulong threadId, RequestOptions options)
    {
        RestChannel? channel = await client.Rest.GetChannelAsync(threadId, options);

        if (channel is null)
            return null;

        if (channel is not RestThreadChannel thread || thread.GuildId != guildId || thread.ParentChannelId != forumId)
            throw new BotCommandException("The mapped channel is not a post in the configured forum.");

        return thread;
    }

    internal async Task<RestThreadChannel> RecoverAsync(RestForumChannel forum, long number, CancellationToken ct)
    {
        mail.RequireMainReady();
        string reference = $"Case #{number}";
        DateTimeOffset? before = null;
        IReadOnlyCollection<RestThreadChannel> page = await forum.GetActiveThreadsAsync(Options(ct));
        bool archived = false;

        while (true)
        {
            // Only check Sylvan's own starters. Staff can rename the thread.
            foreach (RestThreadChannel post in page)
            {
                if (post.GuildId != forum.GuildId || post.ParentChannelId != forum.Id || post.OwnerId != mail.MainId)
                    continue;

                // Forum posts and their starter messages have the same ID.
                IMessage? starter = await post.GetMessageAsync(post.Id, options: Options(ct));

                if (starter?.Author.Id != mail.MainId)
                    continue;

                bool matches = starter.Embeds
                    .Any(embed => embed.Title == reference);

                if (matches || starter.Content.EndsWith($"\n{reference}", Ordinal))
                    return post;
            }

            if (archived)
            {
                if (page.Count < 100)
                    break;

                DateTimeOffset oldest = page.Min(item => item.ArchiveTimestamp);

                if (oldest >= before)
                    break;

                before = oldest;
            }

            archived = true;
            page = await forum.GetPublicArchivedThreadsAsync(limit: 100, before, Options(ct));
        }

        throw new BotCommandException("The earlier post creation could not be confirmed. No replacement was created.");
    }

    internal ForumTag? FindStatusTag(IForumChannel forum, SylvanMailStatus status)
    {
        string name = status.ToString();

        ForumTag? tag = forum.Tags
            .Where(item => item.Name == name)
            .Select(item => (ForumTag?)item)
            .FirstOrDefault();

        if (tag.HasValue)
            _missingTags.Remove(status);
        else if (_missingTags.Add(status))
            logger.Warning("Create the missing ModMail tag {Status} in forum {ForumId}", status, forum.Id);

        return tag;
    }

    internal Task PingAsync(SylvanMailSettings settings, RestThreadChannel thread) =>
        AttemptAsync(
            logger,
            lifetime,
            "unread ping",
            thread.Id,
            ct =>
            {
                mail.RequireMainReady();
                (string ping, AllowedMentions mentions) = StaffMention(settings);
                return thread.SendMessageAsync(ping, options: Options(ct), allowedMentions: mentions);
            });

    // Only confirmed deletion permits replacement. A transient edit failure must still allow the ping and relay.
    internal async Task<bool> OpenForDeliveryAsync(RestThreadChannel thread, CancellationToken ct)
    {
        if (!thread.IsArchived)
            return true;

        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            await OpenAsync(thread, refresh: false, budget.Token);
        }
        catch (HttpException error) when (error is { HttpCode: NotFound, DiscordCode: UnknownChannel })
        {
            return false;
        }
        catch (Exception error) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            LogFailure(logger, "reopen", thread.Id, error);
        }

        return true;
    }

    internal async Task MaintainAsync(MailMaintenance work, Guid id, CancellationToken ct)
    {
        if ((await cases.EligibleAsync(work, id, ct)).TryGet(out SylvanMailConversation? post)
            && await SyncAsync(post, ct) == PostUpdate.Missing)
            await cases.RetireAsync(id, ct);
    }

    internal async Task<PostUpdate> SyncAsync(
        SylvanMailConversation post,
        CancellationToken ct,
        RestForumChannel? forum = null,
        RestThreadChannel? thread = null)
    {
        ulong id = post.ThreadId!.Value;

        try
        {
            mail.RequireMainReady();
            forum ??= await PrivateForumAsync(post.GuildId, post.ForumId, ct);
            thread ??= await FindPostAsync(post.GuildId, post.ForumId, id, Options(ct));

            if (thread is null)
                return PostUpdate.Missing;

            return await UpdateAsync(post, forum, thread, ct);
        }
        catch (HttpException error) when (error is { HttpCode: NotFound, DiscordCode: UnknownChannel } && thread is not null)
        {
            return PostUpdate.Missing;
        }
        catch (Exception error) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            LogFailure(logger, "post sync", id, error);
            return PostUpdate.Unconfirmed;
        }
    }

    private static Task OpenAsync(RestThreadChannel thread, bool refresh, CancellationToken ct) =>
        thread.ModifyAsync(
            properties =>
            {
                properties.Archived = false;

                if (refresh)
                    properties.AutoArchiveDuration = thread.AutoArchiveDuration == ThreadArchiveDuration.OneWeek
                        ? ThreadArchiveDuration.ThreeDays
                        : ThreadArchiveDuration.OneWeek;
            },
            Options(ct));

    private void RequirePrivate(IForumChannel forum)
    {
        if (client.GetGuild(forum.GuildId) is not { IsConnected: true, EveryoneRole: { } everyone })
            throw new BotCommandException("Guild data is not ready. ModMail cannot verify forum privacy.");

        if (everyone.Permissions.Administrator || forum.GetPermissionOverwrite(everyone)?.ViewChannel != PermValue.Deny)
            throw new BotCommandException("The forum is exposed: explicitly deny View Channel to @everyone. No settings were changed.");
    }

    private async Task<PostUpdate> UpdateAsync(SylvanMailConversation post, RestForumChannel forum, RestThreadChannel thread, CancellationToken ct)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool close = post.ClosesAt <= now;
        bool refresh = !close && (post.NextRefreshAt is null || post.NextRefreshAt <= now);

        if (!close && (refresh || thread.IsArchived))
            await OpenAsync(thread, refresh, ct);

        bool applied = await ApplyStatusAsync(forum, thread, post.Status!.Value, close, ct);

        if (close && !thread.IsArchived)
            await thread.ModifyAsync(properties => properties.Archived = true, Options(ct));

        DateTimeOffset? next = refresh ? now.AddDays(1) : post.NextRefreshAt;
        await cases.RecordSyncAsync(post, close, !applied, next, ct);
        return applied ? PostUpdate.Updated : PostUpdate.TagPending;
    }

    private async Task<bool> ApplyStatusAsync(
        RestForumChannel forum,
        RestThreadChannel thread,
        SylvanMailStatus status,
        bool close,
        CancellationToken ct)
    {
        if (FindStatusTag(forum, status) is not { } tag)
            return false;

        IEnumerable<ulong> otherStatuses = forum.Tags
            .Where(item => item.Id != tag.Id && StatusTags.Contains(item.Name, StringComparer.Ordinal))
            .Select(item => item.Id);

        if (thread.AppliedTags.Contains(tag.Id) && !otherStatuses.Any(thread.AppliedTags.Contains))
            return true;

        ulong[] tags = thread.AppliedTags
            .Except(otherStatuses)
            .Union([tag.Id])
            .ToArray();

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            await thread.ModifyAsync(
                properties =>
                {
                    if (close && thread.IsArchived)
                        properties.Archived = false;

                    properties.AppliedTags = tags;
                },
                Options(timeout.Token));

            return true;
        }
        catch (Exception exception) when (!ct.IsCancellationRequested
                                          && exception is not HttpException { HttpCode: NotFound, DiscordCode: UnknownChannel })
        {
            logger.Warning("ModMail could not apply {Status} in post {ThreadId}: {Error}", status, thread.Id, exception.GetType().Name);
            return false;
        }
    }
}