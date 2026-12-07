using System.Globalization;
using System.Net;
using System.Text;
using Discord.Net;
using SylvanBot.Application.Features.Rps;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Rps;

[Group("rps", "Play ranked rock-paper-scissors.")]
[DefaultMemberPermissions(0)]
[RequireContext(ContextType.Guild)]
[UsedImplicitly]
public sealed class RpsModule(RpsGames games, IHostApplicationLifetime lifetime, ILogger logger) : SlashCommandBase
{
    private CancellationToken Stopping => lifetime.ApplicationStopping;
    private string DisplayName => ((IGuildUser)Context.User).DisplayName;

    [SlashCommand("challenge", "Choose your move and what to claim on a ten-minute challenge.")]
    public Task ChallengeAsync() =>
        RespondAsync("Choose your actual play. Only you can see this.", components: MoveButtons("rps:pick").Build(), ephemeral: true);

    [ComponentInteraction("rps:pick:*", ignoreGroupNames: true)]
    public Task PickAsync(Move move) =>
        ((SocketMessageComponent)Context.Interaction).UpdateAsync(message =>
        {
            message.Content = $"Your actual play is **{move
            }**. Choose your **Alleged Play** for the public challenge. You can tell the truth or bluff.";

            message.Components = MoveButtons($"rps:claim:{move}").Build();
        });

    [ComponentInteraction("rps:claim:*:*", ignoreGroupNames: true)]
    public async Task ClaimAsync(Move move, Move allegedPlay)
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
            allegedPlay: allegedPlay,
            submittedAt: click.CreatedAt,
            ct: Stopping);

        IUserMessage post;

        try
        {
            post = await Context.Channel.SendMessageAsync(
                options: new RequestOptions { RetryMode = RetryMode.RetryRatelimit, CancelToken = Stopping },
                allowedMentions: AllowedMentions.None,
                components: ChallengeCard(match, allegedPlay),
                flags: MessageFlags.ComponentsV2);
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
            logger.Warning(ex, "Published RPS challenge {MatchId} as {MessageId}; card ID was not confirmed", match.Id, post.Id);
        }

        await ModifyOriginalResponseAsync(message =>
        {
            message.Content = $"Actual play: **{move}**. Alleged Play: **{allegedPlay}**.";
            message.Components = new ComponentBuilder().Build();
        });
    }

    [ComponentInteraction("rps:play:*:*", ignoreGroupNames: true)]
    public Task PlayAsync(ulong id, Move move) => RespondToCardAsync(id, move);

    [ComponentInteraction("rps:cancel:*", ignoreGroupNames: true)]
    public Task CancelAsync(ulong id) => RespondToCardAsync(id, default);

    [SlashCommand("elo", "Show your overall rating privately.")]
    public Task EloAsync() => ShowRatingAsync(ephemeral: true);

    [SlashCommand("share", "Publish your overall rating in this channel.")]
    public Task ShareAsync() => ShowRatingAsync(ephemeral: false);

    [SlashCommand("leaderboard", "Show global rankings for players with at least five games.")]
    public async Task LeaderboardAsync()
    {
        await DeferAsync(ephemeral: true);
        IReadOnlyList<RpsPlayer> players = await games.LeaderboardAsync(Stopping);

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

    internal static async Task<string> FinishCardAsync(
        IMessageChannel? channel,
        RpsMatch match,
        bool sendResult,
        RpsGames games,
        ILogger logger,
        CancellationToken ct)
    {
        var reply = match.Status == MatchStatus.Cancelled ? "Challenge cancelled." : "Game recorded.";

        if (sendResult && channel is not null)
        {
            try
            {
                await SendResultAsync(channel, match, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.Warning(ex, "Could not confirm delivery of RPS result {MatchId}", match.Id);
                reply = "Game recorded. I couldn’t confirm the result was posted.";

                if (CardIsGone(ex))
                    channel = null;
            }
        }

        try
        {
            if (channel is not null)
                await CloseCardAsync(channel, match.MessageId!.Value, match, ct);
        }
        catch (HttpException ex) when (!ct.IsCancellationRequested && CardIsGone(ex))
        {
            // Discord has already removed the card or its channel.
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.Warning(ex, "Will retry closing RPS card {MatchId}", match.Id);
            return $"{reply} The card update is pending.";
        }

        try
        {
            await games.MarkCardClosedAsync(match.Id, match.MessageId, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.Warning(ex, "Could not record closure of RPS card {MatchId}", match.Id);
        }

        return reply;
    }

    private static string MoveEmoji(Move move) => move switch
    {
        Move.Rock => "🪨",
        Move.Paper => "📄",
        Move.Scissors => "✂️",
        _ => throw new ArgumentOutOfRangeException(nameof(move)),
    };

    private static MessageComponent ChallengeCard(RpsMatch match, Move allegedPlay)
    {
        ContainerBuilder card = new ContainerBuilder()
            .WithAccentColor(new Color(16744512))
            .WithTextDisplay(
                $"## <@{match.ChallengerId}> has issued a challenge\n"
                + $"Alleged Play: {MoveEmoji(allegedPlay)} **{allegedPlay}**. How shall you respond?\n"
                + $"-# {match.OpeningRating} Elo · Sylvan plays if unanswered <t:{match.ExpiresAt.ToUnixTimeSeconds()}:R>");

        foreach (ActionRowBuilder row in MoveButtons($"rps:play:{match.Id}").ActionRows)
            card.WithActionRow(row);

        return new ComponentBuilderV2(card)
            .WithActionRow(new ActionRowBuilder().WithButton("Cancel", $"rps:cancel:{match.Id}", ButtonStyle.Danger))
            .Build();
    }

    private static async Task CloseCardAsync(IMessageChannel channel, ulong messageId, RpsMatch match, CancellationToken ct)
    {
        var challenger = Format.Sanitize(match.ChallengerName);

        await channel.ModifyMessageAsync(
            messageId,
            message =>
            {
                message.AllowedMentions = AllowedMentions.None;

                var summary = match.Status switch
                {
                    MatchStatus.Completed => $"{challenger}’s RPS challenge is complete. {
                        RpsRules.Compare(match.ChallengerMove, match.OpponentMove!.Value).Reason}",
                    MatchStatus.Cancelled => $"{challenger} cancelled the RPS challenge.",
                    MatchStatus.Expired => $"{challenger}’s RPS challenge expired.",
                    _ => throw new InvalidOperationException("The challenge is still open."),
                };

                message.Components = new ComponentBuilderV2().WithTextDisplay(summary).Build();
            },
            new RequestOptions { CancelToken = ct });
    }

    private static Task SendResultAsync(IMessageChannel channel, RpsMatch match, CancellationToken ct)
    {
        var opponentId = match.OpponentId!.Value;

        AllowedMentions mentions = new AllowedMentions
        {
            UserIds = match.ChallengerId == opponentId ? [opponentId] : [match.ChallengerId, opponentId], MentionRepliedUser = false,
        };

        return channel.SendMessageAsync(
            components: ResultCard(match),
            flags: MessageFlags.ComponentsV2,
            messageReference: new MessageReference(match.MessageId!.Value),
            allowedMentions: mentions,
            options: new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit });
    }

    private static MessageComponent ResultCard(RpsMatch match)
    {
        Move opponentMove = match.OpponentMove!.Value;
        var challenger = $"<@{match.ChallengerId}>";
        var opponent = $"<@{match.OpponentId!.Value}>";
        var (score, reason) = RpsRules.Compare(match.ChallengerMove, opponentMove);
        var selfPlay = match.ChallengerId == match.OpponentId;

        var outcome = score switch
        {
            2 => selfPlay ? "Opening move wins" : $"{Format.Sanitize(match.ChallengerName)} wins!",
            0 => selfPlay ? "Reply wins" : $"{Format.Sanitize(match.OpponentName!)} wins!",
            _ => "Draw!",
        };

        var claim = match.AllegedPlay is Move alleged
            ? $"Alleged Play: {MoveEmoji(alleged)} **{alleged}** · **{(alleged == match.ChallengerMove ? "Told the truth" : "Bluffed")}**"
            : "Alleged Play: not recorded";

        ContainerBuilder card = new ContainerBuilder()
            .WithAccentColor(score == 1 ? new Color(0x58A6B4) : new Color(0xE8AC45))
            .WithTextDisplay($"## {(score == 1 ? "🤝" : "🏆")} {outcome}\n{reason}")
            .WithSeparator()
            .WithTextDisplay($"**Challenger** {challenger}\n{claim}\nActual Play: {PlayerLine(match.ChallengerMove, score, match.ChallengerBefore, match.Change)}")
            .WithTextDisplay($"**Opponent** {opponent}\nReply: {PlayerLine(opponentMove, 2 - score, match.OpponentBefore, -match.Change)}")
            .WithTextDisplay(selfPlay ? "-# Self-play" : "-# Ranked RPS");

        return new ComponentBuilderV2(card).Build();

        static string PlayerLine(Move move, int points, int before, int change) =>
            $"{MoveEmoji(move)} **{move}** · `{points}` ★\n-# {before} → {before + change} Elo ({change:+0;-0;0})";
    }

    private static ComponentBuilder MoveButtons(string prefix)
    {
        ComponentBuilder builder = new ComponentBuilder();

        foreach (Move move in Enum.GetValues<Move>())
            builder.WithButton(move.ToString(), $"{prefix}:{move}", ButtonStyle.Primary, new Emoji(MoveEmoji(move)));

        return builder;
    }

    private static bool CardIsGone(Exception ex) =>
        ex is HttpException { DiscordCode: DiscordErrorCode.UnknownMessage or DiscordErrorCode.UnknownChannel };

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

        var reply = await FinishCardAsync(Context.Channel, match, play.HasValue, games, logger, Stopping);
        await ModifyOriginalResponseAsync(message => message.Content = reply);
    }

    private async Task ShowRatingAsync(bool ephemeral)
    {
        await DeferAsync(ephemeral: ephemeral);
        RpsPlayer player = await games.RatingAsync(userId: Context.User.Id, ct: Stopping);

        await ModifyOriginalResponseAsync(message =>
        {
            message.Content = $"{Format.Sanitize(DisplayName)} · {player.Rating} Elo · {player.Games} completed games";
            message.AllowedMentions = AllowedMentions.None;
        });
    }
}
