using Discord.Net;
using SylvanBot.Application.Features.Polls;

namespace SylvanBot.Features.Polls;

public sealed class PollRuntime(DiscordSocketClient client, PollService polls, TimeProvider clock, ILogger logger) : BackgroundService
{
    // Keep database changes and message edits in the same order, even for simultaneous votes.
    private readonly SemaphoreSlim _edits = new SemaphoreSlim(initialCount: 1, maxCount: 1);

    public Task VoteAsync(
        IUserMessage post,
        ulong guildId,
        ulong userId,
        PollChoice choice,
        DotNext.Optional<string> comment,
        CancellationToken ct) =>
        EditAsync(
            async () =>
            {
                StaffPoll poll = await polls.VoteAsync(guildId, post.Id, userId, choice, comment, ct);

                try
                {
                    await RenderAsync(post, poll, PollPresentation.PageCount(poll), ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    throw new BotCommandException("Your vote was saved, but I couldn't update the poll message.", ex);
                }
            },
            ct);

    public Task ShowPageAsync(IUserMessage post, ulong guildId, int page, CancellationToken ct) =>
        EditAsync(
            async () =>
            {
                StaffPoll poll = await polls.GetAsync(guildId, post.Id, ct);
                await RenderAsync(post, poll, page, ct);
            },
            ct);

    public override void Dispose()
    {
        base.Dispose();
        _edits.Dispose();
    }

    internal static Task RenderAsync(IUserMessage post, StaffPoll poll, int page, CancellationToken ct) =>
        post.ModifyAsync(
            message =>
            {
                message.Components = PollPresentation.Build(poll, page);
                message.AllowedMentions = AllowedMentions.None;
            },
            new RequestOptions { CancelToken = ct });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);

        do
            try
            {
                await CheckOpenPollsAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.Error(ex, "Could not load open polls");
            }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static async Task AnnounceAsync(IMessageChannel channel, StaffPoll poll, CancellationToken ct)
    {
        MessageReference originalPoll = new MessageReference(poll.MessageId);

        try
        {
            foreach ((string text, ulong[] voterIds) in PollPresentation.ClosingAnnouncements(poll))
            {
                MessageComponent components = new ComponentBuilderV2()
                    .WithTextDisplay(text)
                    .Build();

                await channel.SendMessageAsync(
                    components: components,
                    flags: MessageFlags.ComponentsV2,
                    messageReference: originalPoll,
                    allowedMentions: new AllowedMentions { UserIds = [.. voterIds], MentionRepliedUser = false },
                    options: new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit });
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Closing announcements are best effort. Never repeat a voter ping.
        }
    }

    private async Task CheckOpenPollsAsync(CancellationToken ct)
    {
        foreach (StaffPoll poll in await polls.GetOpenAsync(ct))
        {
            if (client.GetGuild(poll.GuildId)?.IsConnected != true)
                continue;

            try
            {
                await CheckAsync(poll, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.Warning(ex, "Could not check poll {PollId}", poll.Id);
            }
        }
    }

    private async Task CheckAsync(StaffPoll poll, CancellationToken ct)
    {
        try
        {
            // A cached message cannot tell us whether someone deleted the poll.
            RequestOptions options = new RequestOptions { CancelToken = ct };
            IMessageChannel? channel = (IMessageChannel?)await client.Rest.GetChannelAsync(poll.ChannelId, options);
            IMessage? message = channel is null ? null : await channel.GetMessageAsync(poll.MessageId, options: options);

            if (message is not null && clock.GetUtcNow() < poll.EndsAt)
                return;

            // A failed publication leaves only a placeholder, with no buttons and no result to announce.
            if (message is IUserMessage post && post.Components.OfType<ActionRowComponent>().Any())
            {
                await EditAsync(() => CloseAsync(post, poll.GuildId, ct), ct);
                return;
            }
        }
        catch (HttpException ex) when (ex.DiscordCode is DiscordErrorCode.UnknownMessage or DiscordErrorCode.UnknownChannel)
        {
            // The post can disappear between the read and the closing edit.
        }

        poll.Status = PollStatus.Deleted;
        await polls.SaveStatusAsync(poll, ct);
    }

    private async Task CloseAsync(IUserMessage post, ulong guildId, CancellationToken ct)
    {
        StaffPoll poll = await polls.GetAsync(guildId, post.Id, ct);
        poll.Status = PollStatus.Closed;
        await RenderAsync(post, poll, page: 1, ct);
        await polls.SaveStatusAsync(poll, ct);

        await AnnounceAsync(post.Channel, poll, ct);
    }

    private async Task EditAsync(Func<Task> edit, CancellationToken ct)
    {
        await _edits.WaitAsync(ct);

        try
        {
            await edit();
        }
        finally
        {
            _edits.Release();
        }
    }
}