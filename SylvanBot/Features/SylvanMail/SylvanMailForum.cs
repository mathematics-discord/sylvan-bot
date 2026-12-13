using System.Net;
using Discord.Net;
using Discord.Rest;
using SylvanBot.Application.Features.SylvanMail;
using static SylvanBot.Features.SylvanMail.SylvanMailRequests;

namespace SylvanBot.Features.SylvanMail;

public sealed class SylvanMailForum(DiscordSocketClient client, ILogger logger) : ISylvanMailForum
{
    private static readonly (SylvanMailStatus Status, string Emoji)[] StatusTags =
    [
        (SylvanMailStatus.Unread, "??"),
        (SylvanMailStatus.Unresolved, "?"),
        (SylvanMailStatus.Resolved, "?"),
    ];

    private readonly SemaphoreSlim _tagSetup = new SemaphoreSlim(1, 1);

    public async Task ValidateForumAsync(ulong guildId, ulong forumId, CancellationToken ct)
    {
        SocketGuild guild = client.GetGuild(guildId);

        if (guild is not { IsConnected: true, HasAllMembers: true })
            throw new BotCommandException("Guild/member data is not ready; SylvanMail refuses to guess private access.");

        IForumChannel forum = await GetForumAsync(guildId, forumId, ct);
        OverwritePermissions? everyone = forum.GetPermissionOverwrite(guild.EveryoneRole);

        if (guild.EveryoneRole.Permissions.Administrator || everyone?.ViewChannel != PermValue.Deny)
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

            var changed = false;
            var complete = true;

            foreach ((SylvanMailStatus status, var emoji) in StatusTags)
            {
                ForumTagBuilder? tag = tags.Find(item => string.Equals(item.Name, status.ToString(), StringComparison.Ordinal));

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
                else if (tag.Emoji is not Emoji existing || !string.Equals(existing.Name, emoji, StringComparison.Ordinal))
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
            logger.Warning(exception, "ModMail could not provision status tags in forum {ForumId}", forumId);
            return false;
        }
        finally
        {
            _tagSetup.Release();
        }
    }

    public async Task<ulong[]> ActivePostsAsync(ulong guildId, ulong forumId, CancellationToken ct)
    {
        IForumChannel forum = await GetForumAsync(guildId, forumId, ct);
        IReadOnlyCollection<IThreadChannel> posts = await forum.GetActiveThreadsAsync(Options(ct));

        return posts
            .Where(post => !post.IsArchived && !post.IsLocked)
            .Select(post => post.Id)
            .ToArray();
    }

    public async Task<DotNext.Optional<ulong>> FindPostAsync(ulong guildId, ulong forumId, long number, CancellationToken ct)
    {
        IForumChannel forum = await GetForumAsync(guildId, forumId, ct);
        IReadOnlyCollection<IThreadChannel> active = await forum.GetActiveThreadsAsync(Options(ct));
        var found = await FindMatchingPostAsync(active, number, ct);

        if (found.HasValue)
            return new DotNext.Optional<ulong>(found.Value);

        DateTimeOffset? before = null;

        // Only read Sylvan's own starter messages, never staff discussion. Titles can be freely renamed.
        while (true)
        {
            IReadOnlyCollection<IThreadChannel> archived = await forum.GetPublicArchivedThreadsAsync(100, before, Options(ct));

            found = await FindMatchingPostAsync(archived, number, ct);

            if (found.HasValue)
                return new DotNext.Optional<ulong>(found.Value);

            if (archived.Count < 100)
                break;

            DateTimeOffset oldest = archived.Min(item => item.ArchiveTimestamp);

            if (before.HasValue && oldest >= before.Value)
                throw new BotCommandException("Post reconciliation could not finish safely; no new post was created.");

            before = oldest;
        }

        return default;
    }

    public async Task<ulong> CreatePostAsync(SylvanMailPost post, ulong roleId, string username, CancellationToken ct)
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
                logger.Warning(exception, "ModMail could not reload the status tags in forum {ForumId}", post.ForumId);
            }
        }

        ForumTag[] tags = unread is { } statusTag ? [statusTag] : [];

        if (tags.Length == 0 && forum.Flags.HasFlag(ChannelFlags.RequireTag))
        {
            tags = forum.Tags
                .Take(1)
                .ToArray();
        }

        EmbedBuilder embed = new EmbedBuilder()
            .WithTitle($"Case #{post.Number}")
            .WithDescription(
                "Mention Sylvan or reply to Sylvan with the reply ping enabled to prepare a draft. Only the author can click \U0001F574 to send anonymously, \U0001F9CD to send with their username, or \u274C to cancel. Edit a cancelled draft to prepare it again. \u2705 confirms delivery; errors appear here.")
            .AddField("User ID", $"```\n{post.UserId}\n```")
            .AddField("Username", $"```\n{username}\n```");

        SocketGuildUser? member = client.GetGuild(post.GuildId)?.GetUser(post.UserId);

        if (member is not null)
            embed.AddField("Member", member.Mention);

        IThreadChannel created = await AcceptedAsync(() =>
            forum.CreatePostAsync(
                username,
                // Discord notifications require the role mention in message content, alongside the embed.
                text: roleId == post.GuildId ? "@everyone" : $"<@&{roleId}>",
                embed: embed.Build(),
                options: Options(ct),
                allowedMentions: roleId == post.GuildId
                    ? new AllowedMentions(AllowedMentionTypes.Everyone)
                    : new AllowedMentions { RoleIds = [roleId] },
                tags: tags));

        return created.Id;
    }

    public async Task<PostUpdateOutcome> SyncPostAsync(SylvanMailConversation conversation, bool close, bool refresh, CancellationToken ct)
    {
        var threadId = conversation.ThreadId.GetValueOrDefault();

        try
        {
            IChannel? channel = await client.Rest.GetChannelAsync(threadId, Options(ct));

            if (channel is not RestThreadChannel thread || thread.GuildId != conversation.GuildId || thread.ParentChannelId != conversation.ForumId)
                return PostUpdateOutcome.Missing;

            if (!close && (refresh || thread.IsArchived || thread.IsLocked))
            {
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
            }

            var statusApplied = await ApplyStatusAsync(thread, conversation.Status.GetValueOrDefault(), close, ct);

            if (close && (!thread.IsArchived || !thread.IsLocked))
            {
                // An already archived but unlocked post needs to be active to change its lock.
                if (thread.IsArchived)
                    await thread.ModifyAsync(properties => properties.Archived = false, Options(ct));

                await thread.ModifyAsync(
                    properties =>
                    {
                        properties.Archived = true;
                        properties.Locked = true;
                    },
                    Options(ct));
            }

            return statusApplied ? PostUpdateOutcome.Updated : PostUpdateOutcome.TagPending;
        }
        catch (HttpException exception) when (exception.HttpCode == HttpStatusCode.NotFound
                                              && exception.DiscordCode == DiscordErrorCode.UnknownChannel)
        {
            return PostUpdateOutcome.Missing;
        }
    }

    public async Task SendStatusNoticeAsync(ulong threadId, string content, CancellationToken ct)
    {
        IMessageChannel thread = await MessageChannelAsync(client, threadId, ct);
        await AcceptedAsync(() => thread.SendMessageAsync(content, options: Options(ct), allowedMentions: AllowedMentions.None));
    }

    private async Task<bool> ApplyStatusAsync(RestThreadChannel thread, SylvanMailStatus status, bool close, CancellationToken ct)
    {
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));

            IForumChannel forum = await GetForumAsync(thread.GuildId, thread.ParentChannelId, timeout.Token);
            ForumTag tag = FindStatusTag(forum, status) ?? throw new BotCommandException($"The {status} forum tag is unavailable.");

            HashSet<ulong> statusIds = forum.Tags
                .Where(item => StatusTags.Any(pair => string.Equals(item.Name, pair.Status.ToString(), StringComparison.Ordinal)))
                .Select(item => item.Id)
                .ToHashSet();

            var tags = thread.AppliedTags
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
            logger.Warning(exception, "ModMail could not apply {Status} in post {ThreadId}", status, thread.Id);
            return false;
        }
    }

    private static ForumTag? FindStatusTag(IForumChannel forum, SylvanMailStatus status) =>
        forum.Tags
            .Where(tag => string.Equals(tag.Name, status.ToString(), StringComparison.Ordinal))
            .Select(tag => (ForumTag?)tag)
            .FirstOrDefault();

    private async Task<ulong?> FindMatchingPostAsync(IEnumerable<IThreadChannel> posts, long number, CancellationToken ct)
    {
        IEnumerable<IThreadChannel> ownPosts = posts
            .Where(post => post.OwnerId == client.CurrentUser.Id);

        var caseReference = $"Case #{number}";

        foreach (IThreadChannel post in ownPosts)
        {
            // Forum posts and their starter messages have the same ID.
            IMessage? starter = await post.GetMessageAsync(post.Id, options: Options(ct));

            if (starter?.Author.Id != client.CurrentUser.Id)
                continue;

            var matchesEmbed = starter.Embeds
                .Any(embed => string.Equals(embed.Title, caseReference, StringComparison.Ordinal));

            var matches = matchesEmbed || starter.Content.EndsWith($"\n{caseReference}", StringComparison.Ordinal);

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