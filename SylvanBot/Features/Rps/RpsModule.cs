using System.Globalization;
using System.Net;
using System.Text;
using Discord.Net;
using SylvanBot.Application.Features.Rps;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Rps;

[Group("rps", "Play ranked nine-move rock-paper-scissors.")]
[RequireContext(ContextType.Guild)]
[UsedImplicitly]
public sealed class RpsModule(RpsGames games, IHostApplicationLifetime lifetime, ILogger logger) : SlashCommandBase
{
    private static readonly string[] MoveEmoji = ["🪨", "🔥", "✂️", "🧍", "🧽", "📄", "💨", "💧", "🔫"];
    private CancellationToken Stopping => lifetime.ApplicationStopping;
    private string DisplayName => ((IGuildUser)Context.User).DisplayName;

    [SlashCommand("challenge", "Pick a secret move and open a ten-minute challenge.")]
    public Task ChallengeAsync() =>
        RespondAsync("Choose your move to publish a ranked challenge.", components: MoveButtons("rps:pick").Build(), ephemeral: true);

    [ComponentInteraction("rps:pick:*", ignoreGroupNames: true)]
    public async Task PickAsync(Move move)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        await click.DeferAsync();

        RpsMatch match = await games.OpenAsync(
            id: click.Message.Id,
            guildId: Context.Guild.Id,
            channelId: Context.Channel.Id,
            challengerId: Context.User.Id,
            name: DisplayName,
            move: move,
            submittedAt: click.CreatedAt,
            ct: Stopping);

        ComponentBuilder controls = MoveButtons($"rps:play:{match.Id}")
            .WithButton("Cancel", CancelId(match.Id), ButtonStyle.Danger, row: 3);

        IUserMessage post;

        try
        {
            post = await Context.Channel.SendMessageAsync(
                $"**{Format.Sanitize(match.ChallengerName)}** ({match.OpeningRating} Elo) challenges you to RPS-9!\n"
                + $"Choose a move before <t:{match.ExpiresAt.ToUnixTimeSeconds()}:R>.",
                options: new RequestOptions { RetryMode = RetryMode.RetryRatelimit, CancelToken = Stopping },
                allowedMentions: AllowedMentions.None,
                components: controls.Build());
        }
        catch (HttpException ex) when ((int)ex.HttpCode is >= 400 and < 500 && ex.HttpCode != HttpStatusCode.RequestTimeout)
        {
            await games.DiscardUnpublishedAsync(match.Id, Stopping);
            throw new BotCommandException("Discord refused the challenge post. You can open another challenge.", ex);
        }
        catch (Exception ex)
        {
            throw new BotCommandException(
                "I couldn't confirm whether Discord published your challenge. If it appeared, it is playable for ten minutes.",
                ex);
        }

        try
        {
            await games.RecordMessageAsync(match.Id, post.Id, Stopping);
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Published RPS challenge {MatchId} as {MessageId}; will recover the card", match.Id, post.Id);
        }

        await ModifyOriginalResponseAsync(message =>
        {
            message.Content = $"{move} locked in.";
            message.Components = new ComponentBuilder().Build();
        });
    }

    [ComponentInteraction("rps:play:*:*", ignoreGroupNames: true)]
    public Task PlayAsync(ulong id, Move move) => RespondToCardAsync(id, move);

    [ComponentInteraction("rps:cancel:*", ignoreGroupNames: true)]
    public Task CancelAsync(ulong id) => RespondToCardAsync(id, default);

    [SlashCommand("elo", "Show your guild rating privately.")]
    public Task EloAsync() => ShowRatingAsync(ephemeral: true);

    [SlashCommand("share", "Publish your guild rating in this channel.")]
    public Task ShareAsync() => ShowRatingAsync(ephemeral: false);

    [SlashCommand("leaderboard", "Show guild rankings for players with at least five games.")]
    public async Task LeaderboardAsync()
    {
        await DeferAsync(ephemeral: true);
        IReadOnlyList<RpsPlayer> players = await games.LeaderboardAsync(Context.Guild.Id, Stopping);

        if (players.Count == 0)
        {
            await FollowupAsync("Nobody has completed five games yet.", ephemeral: true);
            return;
        }

        StringBuilder page = new StringBuilder();

        for (var index = 0; index < players.Count; index++)
        {
            RpsPlayer player = players[index];
            page.AppendLine(CultureInfo.InvariantCulture, $"{index + 1}. <@{player.UserId}> · {player.Rating} Elo · {player.Games} games");

            if (page.Length <= 1850 && index != players.Count - 1)
                continue;

            await FollowupAsync(page.ToString(), ephemeral: true, allowedMentions: AllowedMentions.None);
            page.Clear();
        }
    }

    internal static string CancelId(ulong id) => $"rps:cancel:{id}";

    internal static async Task CloseCardAsync(IMessageChannel channel, ulong messageId, RpsMatch match, CancellationToken ct)
    {
        var challenger = Format.Sanitize(match.ChallengerName);

        var text = match.Status switch
        {
            MatchStatus.Cancelled => $"{challenger} cancelled the RPS-9 challenge.",
            MatchStatus.Expired => $"{challenger}’s RPS-9 challenge expired.",
            MatchStatus.Completed => Result(match, challenger),
            _ => throw new InvalidOperationException("The challenge is still open."),
        };

        await channel.ModifyMessageAsync(
            messageId,
            message =>
            {
                message.Content = text;
                message.Components = new ComponentBuilder().Build();
                message.AllowedMentions = AllowedMentions.None;
            },
            new RequestOptions { CancelToken = ct });
    }

    private static string Result(RpsMatch match, string challenger)
    {
        var opponent = Format.Sanitize(match.OpponentName!);
        var (score, reason) = RpsRules.Compare(match.ChallengerMove, match.OpponentMove!.Value);
        var outcome = score switch { 1 => $"{challenger} wins!", 0 => $"{opponent} wins!", _ => "Draw!" };

        return $"**{outcome}** {reason}\n"
               + $"{challenger} · {match.ChallengerMove} · {RatingLine(match.ChallengerBefore, match.Change)}\n"
               + $"{opponent} · {match.OpponentMove} · {RatingLine(match.OpponentBefore, -match.Change)}";
    }

    private static string RatingLine(int before, int change) => $"{before} → {before + change} Elo ({change:+0;-0;0})";

    private static ComponentBuilder MoveButtons(string prefix)
    {
        ComponentBuilder builder = new ComponentBuilder();

        foreach (Move move in Enum.GetValues<Move>())
            builder.WithButton(move.ToString(), $"{prefix}:{move}", ButtonStyle.Secondary, new Emoji(MoveEmoji[(int)move]), row: (int)move / 3);

        return builder;
    }

    private async Task RespondToCardAsync(ulong id, DotNext.Optional<Move> play)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        await click.DeferLoadingAsync(ephemeral: true);

        if (click.Message.Author.Id != Context.Client.CurrentUser.Id)
            throw new BotCommandException("Use a button on Sylvan’s challenge.");

        RpsMatch match = await games.RespondAsync(
            id,
            guildId: Context.Guild.Id,
            channelId: Context.Channel.Id,
            messageId: click.Message.Id,
            userId: Context.User.Id,
            DisplayName,
            play,
            Stopping);

        var reply = play.HasValue ? "Game recorded." : "Challenge cancelled.";

        try
        {
            await CloseCardAsync(Context.Channel, click.Message.Id, match, Stopping);
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Will retry closing RPS card {MatchId}", id);
            await ModifyOriginalResponseAsync(message => message.Content = $"{reply} The card update is pending.");
            return;
        }

        try
        {
            await games.MarkCardClosedAsync(id, messageId: click.Message.Id, Stopping);
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Updated RPS card {MatchId} but could not record the edit", id);
        }

        await ModifyOriginalResponseAsync(message => message.Content = reply);
    }

    private async Task ShowRatingAsync(bool ephemeral)
    {
        await DeferAsync(ephemeral: ephemeral);
        RpsPlayer player = await games.RatingAsync(guildId: Context.Guild.Id, userId: Context.User.Id, Stopping);

        await ModifyOriginalResponseAsync(message =>
        {
            message.Content = $"{Format.Sanitize(DisplayName)} · {player.Rating} Elo · {player.Games} completed games";
            message.AllowedMentions = AllowedMentions.None;
        });
    }
}