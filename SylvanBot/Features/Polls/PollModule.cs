using SylvanBot.Application.Features.Polls;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Polls;

[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed class PollModule(PollService polls, PollRuntime runtime, TimeProvider clock, IHostApplicationLifetime lifetime) : SlashCommandBase
{
    private CancellationToken Stopping => lifetime.ApplicationStopping;

    [SlashCommand("poll", "Create a YEA, NAY, or ABSTAIN poll in this channel.")]
    [DefaultMemberPermissions(GuildPermission.ModerateMembers)]
    public Task PollAsync(
        [Choice("Public", (int)PollType.Public)]
        [Choice("Public with comments", (int)PollType.PublicWithComments)]
        [Choice("Anonymous", (int)PollType.Anonymous)]
        int type,
        [Choice("12 hours", value: 12)]
        [Choice("24 hours", value: 24)]
        [Choice("2 days", value: 48)]
        [Choice("3 days", value: 72)]
        [Choice("5 days", value: 120)]
        int duration) =>
        RespondWithModalAsync<PollQuestionModal>($"poll:create:{(PollType)type}:{duration}");

    [ModalInteraction("poll:create:*:*")]
    public async Task CreateAsync(PollType type, int hours, PollQuestionModal modal)
    {
        if (string.IsNullOrWhiteSpace(modal.Question))
            throw new BotCommandException("Enter a poll question.");

        await DeferAsync(ephemeral: true);

        // Reserve a real message ID before saving. Voting is only enabled after the insert succeeds.
        IUserMessage post = await Context.Channel.SendMessageAsync(
            components: new ComponentBuilderV2().WithTextDisplay("Creating poll…").Build(),
            flags: MessageFlags.ComponentsV2,
            allowedMentions: AllowedMentions.None,
            options: new RequestOptions { CancelToken = Stopping, RetryMode = RetryMode.RetryRatelimit });

        StaffPoll poll;

        try
        {
            poll = await polls.CreateAsync(
                Context.Guild.Id,
                Context.Channel.Id,
                post.Id,
                Context.User.Id,
                modal.Question.Trim(),
                type,
                post.CreatedAt,
                TimeSpan.FromHours(hours),
                Stopping);
        }
        catch (Exception) when (!Stopping.IsCancellationRequested)
        {
            await post.DeleteAsync();
            throw;
        }

        try
        {
            await PollRuntime.RenderAsync(post, poll, page: 1, Stopping);
        }
        catch (Exception ex) when (!Stopping.IsCancellationRequested)
        {
            throw new BotCommandException(
                $"Poll #{poll.Id:D3} was saved. Check the post before trying again. If it still says “Creating poll…”, delete it.",
                ex);
        }

        await ModifyOriginalResponseAsync(response => response.Content = $"Poll #{poll.Id:D3} created.");
    }

    [ComponentInteraction("poll:comment:*")]
    public async Task CommentAsync(PollChoice choice)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        StaffPoll poll = await polls.GetAsync(Context.Guild.Id, click.Message.Id, Stopping);
        poll.EnsureOpen(clock.GetUtcNow());
        PollVote? previous = poll.Votes.SingleOrDefault(vote => vote.UserId == Context.User.Id);

        await RespondWithModalAsync(
            $"poll:submit:{choice}",
            new PollCommentModal
            {
                Title = $"Poll #{poll.Id:D3} — {choice.ToString().ToUpperInvariant()}", Comment = previous?.Comment ?? string.Empty,
            });
    }

    [ComponentInteraction("poll:vote:*")]
    public async Task VoteAsync(PollChoice choice)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        await click.DeferAsync();
        await runtime.VoteAsync(click.Message, Context.Guild.Id, Context.User.Id, choice, comment: default, Stopping);
    }

    [ModalInteraction("poll:submit:*")]
    public async Task SubmitAsync(PollChoice choice, PollCommentModal modal)
    {
        SocketModal submission = (SocketModal)Context.Interaction;
        await submission.DeferAsync();
        await runtime.VoteAsync(submission.Message, Context.Guild.Id, Context.User.Id, choice, modal.Comment ?? string.Empty, Stopping);
    }

    [ComponentInteraction("poll:page:*")]
    public async Task PageAsync(int page)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        await click.DeferAsync();
        await runtime.ShowPageAsync(click.Message, Context.Guild.Id, page, Stopping);
    }
}