using SylvanBot.Application.Features.Polls;

namespace SylvanBot.Features.Polls;

internal static class PollPresentation
{
    internal static int PageCount(StaffPoll poll) => Math.Max(val1: 1, ((poll.Votes.Count + PageSize(poll)) - 1) / PageSize(poll));

    internal static MessageComponent Build(StaffPoll poll, int page = 1)
    {
        bool closed = poll.Status == PollStatus.Closed;
        string verb = closed ? "ended" : "ends";
        string heading = $"### Poll #{poll.Id:D3} by <@{poll.AuthorId}> — {verb} <t:{poll.EndsAt.ToUnixTimeSeconds()}:R>";

        ComponentBuilderV2 card = new ComponentBuilderV2()
            .WithTextDisplay($"{heading}\n{poll.Question}\n\n{Counts(poll)}")
            .WithSeparator();

        string action = poll.Type == PollType.PublicWithComments ? "comment" : "vote";

        ActionRowBuilder buttons = new ActionRowBuilder()
            .WithButton("YEA", $"poll:{action}:Yea", ButtonStyle.Success, disabled: closed)
            .WithButton("NAY", $"poll:{action}:Nay", ButtonStyle.Danger, disabled: closed)
            .WithButton("ABSTAIN", $"poll:{action}:Abstain", ButtonStyle.Primary, disabled: closed);

        if (poll.Type != PollType.Anonymous)
        {
            int pages = PageCount(poll);
            page = Math.Clamp(page, min: 1, pages);

            card.WithTextDisplay(VoterList(poll, page))
                .WithSeparator()
                .WithTextDisplay($"-# Page {page}/{pages}");

            buttons.WithButton(label: null, $"poll:page:{page - 1}", ButtonStyle.Secondary, new Emoji("⬅️"), disabled: page == 1);
            buttons.WithButton(label: null, $"poll:page:{page + 1}", ButtonStyle.Secondary, new Emoji("➡️"), disabled: page == pages);
        }

        return card.WithActionRow(buttons).Build();
    }

    internal static IEnumerable<(string Text, ulong[] VoterIds)> ClosingAnnouncements(StaffPoll poll)
    {
        string result = $"### Poll #{poll.Id:D3} ended\n{poll.Question}\n\n{Counts(poll)}";

        if (poll.Type == PollType.Anonymous || poll.Votes.Count == 0)
        {
            yield return (result, []);
            yield break;
        }

        // Discord allows up to 100 explicit user mentions per message.
        IEnumerable<ulong[]> batches = poll.Votes
            .Select(vote => vote.UserId)
            .Chunk(100);

        foreach (ulong[] voterIds in batches)
        {
            IEnumerable<string> mentions = voterIds
                .Select(id => $"<@{id}>");

            yield return (result + "\nVoters: " + string.Join(", ", mentions), voterIds);
        }
    }

    // Ten full comments plus the longest question fit without splitting a voter across pages.
    private static int PageSize(StaffPoll poll) => poll.Type == PollType.PublicWithComments ? 10 : 50;

    private static string Counts(StaffPoll poll)
    {
        int yea = poll.Votes.Count(vote => vote.Choice == PollChoice.Yea);
        int nay = poll.Votes.Count(vote => vote.Choice == PollChoice.Nay);
        int abstain = poll.Votes.Count(vote => vote.Choice == PollChoice.Abstain);

        return $"✅: {yea} / ❌: {nay} / 🔘: {abstain}";
    }

    private static string VoterList(StaffPoll poll, int page)
    {
        if (poll.Votes.Count == 0)
            return "No votes yet.";

        int size = PageSize(poll);

        IEnumerable<string> lines = poll.Votes
            .OrderBy(vote => vote.VotedAt)
            .ThenBy(vote => vote.UserId)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(VoterLine);

        return string.Join("\n", lines);
    }

    private static string VoterLine(PollVote vote)
    {
        string icon = vote.Choice switch
        {
            PollChoice.Yea => "✅",
            PollChoice.Nay => "❌",
            PollChoice.Abstain => "🔘",
            _ => throw new ArgumentOutOfRangeException(nameof(vote)),
        };

        string comment = vote.Comment is null ? string.Empty : $": {vote.Comment}";
        return $"- {icon} - <@{vote.UserId}>{comment}";
    }
}