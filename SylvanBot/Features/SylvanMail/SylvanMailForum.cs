using Discord.Net;
using Discord.Rest;
using SylvanBot.Application.Features.SylvanMail;
using static System.Net.HttpStatusCode;
using static System.StringComparison;
using static Discord.DiscordErrorCode;
using static SylvanBot.Application.Features.SylvanMail.PostUpdateOutcome;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class SylvanMailForum(DiscordSocketClient client, SylvanMailClient mail, ILogger logger) : ISylvanMailForum
{
    private static readonly (SylvanMailStatus Status, string Emoji)[] StatusTags =
    [
        (SylvanMailStatus.Unread, "\U0001F518"),
        (SylvanMailStatus.Unresolved, "\u274C"),
        (SylvanMailStatus.Resolved, "\u2705"),
    ];

    private readonly SemaphoreSlim _tagSetup = new SemaphoreSlim(initialCount: 1, maxCount: 1);

    public async Task ValidateForumAsync(ulong guildId, ulong forumId, CancellationToken ct)
    {
        mail.RequireMainReady();
        SocketGuild guild = client.GetGuild(guildId);

        if (guild is not { IsConnected: true, EveryoneRole: { } everyoneRole })
            throw new BotCommandException("Guild data is not ready. ModMail cannot verify forum privacy.");

        IForumChannel forum = await GetForumAsync(guildId, forumId, ct);
        OverwritePermissions? everyone = forum.GetPermissionOverwrite(everyoneRole);

        if (everyoneRole.Permissions.Administrator || everyone?.ViewChannel != PermValue.Deny)
            throw new BotCommandException("The forum is exposed: explicitly deny View Channel to @everyone. No settings were changed.");
    }

    public async Task<bool> EnsureStatusTagsAsync(ulong guildId, ulong forumId, CancellationToken ct)
    {
        // Startup, configuration and a new post can all discover missing tags.
        await _tagSetup.WaitAsync(ct);

        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));

            IForumChannel forum = await GetForumAsync(guildId, forumId, timeout.Token);

            List<ForumTagBuilder> tags = forum.Tags
                .Select(tag => new ForumTagBuilder(tag.Name, tag.Id, tag.IsModerated, tag.Emoji))
                .ToList();

            bool changed = false;
            bool complete = true;

            foreach ((SylvanMailStatus status, string emoji) in StatusTags)
            {
                ForumTagBuilder? tag = tags.Find(item => string.Equals(item.Name, status.ToString(), Ordinal));

                if (tag is null)
                {
                    if (tags.Count == 20)
                    {
                        complete = false;
                        continue;
                    }

                    tags.Add(new ForumTagBuilder { Name = status.ToString(), Emoji = new Emoji(emoji) });
                    changed = true;
                }
                else if (tag.Emoji is not Emoji existing || !string.Equals(existing.Name, emoji, Ordinal))
                {
                    tag.Emoji = new Emoji(emoji);
                    changed = true;
                }
            }

            if (changed)
            {
                IForumTag[] updatedTags = tags
                    .Select(IForumTag (tag) => tag.Build())
                    .ToArray();

                await forum.ModifyAsync(properties => properties.Tags = updatedTags, Options(timeout.Token));
            }

            if (!complete)
                logger.Warning("ModMail forum {ForumId} needs space for all three status tags", forumId);

            return complete;
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            logger.Warning("ModMail could not provision status tags in forum {ForumId}: {Error}", forumId, exception.GetType().Name);
            return false;
        }
        finally
        {
            _tagSetup.Release();
        }
    }

    public async Task<ulong> RecoverPostAsync(SylvanMailConversation post, CancellationToken ct)
    {
        mail.RequireMainReady();
        IForumChannel forum = await GetForumAsync(post.GuildId, post.ForumId, ct);
        IReadOnlyCollection<IThreadChannel> active = await forum.GetActiveThreadsAsync(Options(ct));

        if (await FindMatchingPostAsync(active, post.Number, ct) is { } found)
            return found;

        DateTimeOffset? before = null;

        while (true)
        {
            IReadOnlyCollection<IThreadChannel> archived = await forum.GetPublicArchivedThreadsAsync(limit: 100, before, Options(ct));

            if (await FindMatchingPostAsync(archived, post.Number, ct) is { } recovered)
                return recovered;

            if (archived.Count < 100)
                break;

            DateTimeOffset oldest = archived.Min(item => item.ArchiveTimestamp);

            if (oldest >= before)
                break;

            before = oldest;
        }

        throw new BotCommandException("The earlier post creation could not be confirmed. No replacement was created.");
    }

    public async Task<(ulong ThreadId, bool StatusPending)> CreatePostAsync(
        SylvanMailConversation post,
        ulong roleId,
        string username,
        CancellationToken ct)
    {
        IForumChannel forum = await GetForumAsync(post.GuildId, post.ForumId, ct);
        ForumTag? unread = FindStatusTag(forum, SylvanMailStatus.Unread);

        if (unread is null)
        {
            await EnsureStatusTagsAsync(post.GuildId, post.ForumId, ct);

            try
            {
                forum = await GetForumAsync(post.GuildId, post.ForumId, ct);
                unread = FindStatusTag(forum, SylvanMailStatus.Unread);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.Warning("ModMail could not reload the status tags in forum {ForumId}: {Error}", post.ForumId, exception.GetType().Name);
            }
        }

        ForumTag[] tags = unread is { } statusTag ? [statusTag] : [];

        if (tags.Length == 0 && forum.Flags.HasFlag(ChannelFlags.RequireTag))
            tags = forum.Tags
                .Take(1)
                .ToArray();

        EmbedBuilder embed = new EmbedBuilder()
            .WithTitle($"Case #{post.Number}")
            .WithDescription(
                "Mention Sylvan or reply to Sylvan with the reply ping enabled to prepare a draft. "
                + "Only the author can click \U0001F574 to send anonymously, \U0001F9CD to send with their username, or \u274C to cancel. "
                + "Drafts expire after 30 minutes or a restart. Write a new post after cancellation or expiry. "
                + "\u2705 confirms delivery. Errors appear here.")
            .AddField("User ID", $"```\n{post.UserId}\n```")
            .AddField("Username", $"```\n{username}\n```");

        SocketGuildUser? member = client.GetGuild(post.GuildId)?.GetUser(post.UserId);

        if (member is not null)
            embed.AddField("Member", member.Mention);

        mail.RequireMainReady();

        (string ping, AllowedMentions mentions) = StaffMention(post.GuildId, roleId);
        Embed starter = embed.Build();
        ct.ThrowIfCancellationRequested();

        return await AcceptedAsync(async () =>
        {
            IThreadChannel created = await forum.CreatePostAsync(
                username,
                archiveDuration: ThreadArchiveDuration.OneWeek,
                text: ping,
                embed: starter,
                options: Options(ct),
                allowedMentions: mentions,
                tags: tags);

            return (created.Id, StatusPending: unread is null || !created.AppliedTags.Contains(unread.Value.Id));
        });
    }

    public async Task PingAsync(SylvanMailSettings settings, ulong threadId, CancellationToken ct)
    {
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            mail.RequireMainReady();

            IMessageChannel thread = client.GetChannel(threadId) as SocketThreadChannel
                ?? await MessageChannelAsync(client, threadId, timeout.Token);

            (string ping, AllowedMentions mentions) = StaffMention(settings.GuildId, settings.RoleId);
            await thread.SendMessageAsync(ping, options: Options(timeout.Token), allowedMentions: mentions);
        }
        catch (Exception error)
        {
            LogFailure(logger, "unread ping", threadId, error);
        }
    }

    public async Task<PostUpdateOutcome> SyncPostAsync(SylvanMailConversation conversation, bool close, bool refresh, CancellationToken ct)
    {
        ulong threadId = conversation.ThreadId.GetValueOrDefault();
        DotNext.Optional<DateTimeOffset> deadline = conversation.ClosesAt.ToOptional();

        try
        {
            IChannel? channel = await client.Rest.GetChannelAsync(threadId, Options(ct));

            if (channel is null)
                return new Missing { Deadline = deadline };

            if (channel is not RestThreadChannel thread || thread.GuildId != conversation.GuildId || thread.ParentChannelId != conversation.ForumId)
                throw new BotCommandException("The mapped channel is not a post in the configured forum.");

            if (!close && (refresh || thread.IsArchived || thread.IsLocked))
                await thread.ModifyAsync(
                    properties =>
                    {
                        properties.Archived = false;
                        properties.Locked = false;

                        if (refresh)
                            properties.AutoArchiveDuration = thread.AutoArchiveDuration == ThreadArchiveDuration.OneWeek
                                ? ThreadArchiveDuration.ThreeDays
                                : ThreadArchiveDuration.OneWeek;
                    },
                    Options(ct));

            bool statusApplied = await ApplyStatusAsync(thread, conversation.Status.GetValueOrDefault(), close, ct);

            PostUpdateOutcome outcome = statusApplied
                ? new Updated { Deadline = deadline }
                : new TagPending { Deadline = deadline };

            if (!close || thread is { IsArchived: true, IsLocked: true })
                return outcome;

            if (thread.IsArchived)
                await thread.ModifyAsync(properties => properties.Archived = false, Options(ct));

            await thread.ModifyAsync(
                properties =>
                {
                    properties.Archived = true;
                    properties.Locked = true;
                },
                Options(ct));

            return outcome;
        }
        catch (HttpException exception) when (exception is { HttpCode: NotFound, DiscordCode: UnknownChannel })
        {
            return new Missing { Deadline = deadline };
        }
    }

    private static (string Text, AllowedMentions Mentions) StaffMention(ulong guildId, ulong roleId) =>
        roleId == guildId
            ? ("@everyone", new AllowedMentions(AllowedMentionTypes.Everyone))
            : ($"<@&{roleId}>", new AllowedMentions { RoleIds = [roleId] });

    private static ForumTag? FindStatusTag(IForumChannel forum, SylvanMailStatus status) =>
        forum.Tags
            .Where(tag => string.Equals(tag.Name, status.ToString(), Ordinal))
            .Select(tag => (ForumTag?)tag)
            .FirstOrDefault();

    private async Task<bool> ApplyStatusAsync(RestThreadChannel thread, SylvanMailStatus status, bool close, CancellationToken ct)
    {
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));

            IForumChannel forum = await GetForumAsync(thread.GuildId, thread.ParentChannelId, timeout.Token);
            ForumTag tag = FindStatusTag(forum, status) ?? throw new BotCommandException($"The {status} forum tag is unavailable.");

            HashSet<ulong> statusIds = forum.Tags
                .Where(item => StatusTags.Any(pair => string.Equals(item.Name, pair.Status.ToString(), Ordinal)))
                .Select(item => item.Id)
                .ToHashSet();

            ulong[] tags = thread.AppliedTags
                .Where(id => !statusIds.Contains(id))
                .Append(tag.Id)
                .ToArray();

            if (thread.AppliedTags.ToHashSet().SetEquals(tags))
                return true;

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
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            logger.Warning("ModMail could not apply {Status} in post {ThreadId}: {Error}", status, thread.Id, exception.GetType().Name);
            return false;
        }
    }

    private async Task<ulong?> FindMatchingPostAsync(IEnumerable<IThreadChannel> posts, long number, CancellationToken ct)
    {
        // Only check Sylvan's own starters. Staff can rename the thread.
        IEnumerable<IThreadChannel> ownPosts = posts
            .Where(post => post.OwnerId == mail.MainId);

        string caseReference = $"Case #{number}";

        foreach (IThreadChannel post in ownPosts)
        {
            // Forum posts and their starter messages have the same ID.
            IMessage? starter = await post.GetMessageAsync(post.Id, options: Options(ct));

            if (starter?.Author.Id != mail.MainId)
                continue;

            bool matchesEmbed = starter.Embeds
                .Any(embed => string.Equals(embed.Title, caseReference, Ordinal));

            bool matches = matchesEmbed || starter.Content.EndsWith($"\n{caseReference}", Ordinal);

            if (matches)
                return post.Id;
        }

        return null;
    }

    private async Task<IForumChannel> GetForumAsync(ulong guildId, ulong forumId, CancellationToken ct)
    {
        RestChannel channel = await client.Rest.GetChannelAsync(forumId, Options(ct));

        if (channel is not IForumChannel forum || forum.GuildId != guildId || channel is IMediaChannel)
            throw new BotCommandException("The configured target is not an accessible forum in this guild.");

        return forum;
    }
}