using SylvanBot.Application.Features.Polls;
using SylvanBot.Features.Polls;

namespace SylvanBot.Tests.Features.Polls;

public sealed class PollTests
{
    private static readonly DateTimeOffset Deadline = DateTimeOffset.UnixEpoch.AddDays(1);

    [Test]
    public void RecastingUpdatesOneVoteAndAnEmptyCommentClearsIt()
    {
        StaffPoll poll = new StaffPoll { Question = "Tea?", Type = PollType.PublicWithComments, EndsAt = Deadline };
        poll.CastVote(1, PollChoice.Yea, "Yes", Deadline.AddMinutes(-3));
        poll.CastVote(1, PollChoice.Yea, "**Yes**\r\n<@2>", Deadline.AddMinutes(-2));

        PollVote vote = poll.Votes.Single();
        vote.Comment.ShouldBe("**Yes** <@2>");
        vote.VotedAt.ShouldBe(Deadline.AddMinutes(-2));

        poll.CastVote(1, PollChoice.Abstain, string.Empty, Deadline.AddMinutes(-1));

        poll.Votes.Single().ShouldBeSameAs(vote);
        vote.Choice.ShouldBe(PollChoice.Abstain);
        vote.Comment.ShouldBeNull();
        vote.VotedAt.ShouldBe(Deadline.AddMinutes(-1));
    }

    [Test]
    public void ACommentSubmittedAtTheDeadlineCannotChangeTheVoteEvenBeforeMaintenanceRuns()
    {
        StaffPoll poll = new StaffPoll { Question = "Tea?", Type = PollType.PublicWithComments, EndsAt = Deadline };
        poll.CastVote(1, PollChoice.Yea, "Yes", Deadline.AddSeconds(-1));

        Should.Throw<BotCommandException>(() => poll.CastVote(1, PollChoice.Nay, "No", Deadline));

        poll.Votes.Single().Choice.ShouldBe(PollChoice.Yea);
    }

    [Test]
    public void AnonymousResultsDoNotIdentifyParticipantsEvenForAUnanimousVote()
    {
        StaffPoll poll = new StaffPoll { Id = 42, Question = "Tea?", Type = PollType.Anonymous, EndsAt = Deadline };
        poll.CastVote(123456789, PollChoice.Yea, default, Deadline.AddMinutes(-1));

        (string result, ulong[] voterIds) = PollPresentation.ClosingAnnouncements(poll)
            .Single();

        voterIds.ShouldBeEmpty();
        result.ShouldNotContain("123456789");
        result.ShouldContain("✅: 1");
    }

    [Test]
    public void ClosingAnnouncements_With101PublicVoters_RepeatTheResultAndMentionEachVoterOnce()
    {
        StaffPoll poll = new StaffPoll { Question = "Tea?", Type = PollType.Public, EndsAt = Deadline };
        ulong[] voters = Enumerable.Range(1, 101)
            .Select(id => (ulong)id)
            .ToArray();

        foreach (ulong id in voters)
            poll.CastVote(id, PollChoice.Yea, default, Deadline.AddMinutes(-1));

        (string Text, ulong[] VoterIds)[] replies = PollPresentation.ClosingAnnouncements(poll)
            .ToArray();

        replies.Length.ShouldBe(2);
        replies.ShouldAllBe(reply => reply.Text.Contains("Tea?") && reply.Text.Contains("✅: 101"));
        replies[0].VoterIds.Length.ShouldBe(100);
        replies
            .SelectMany(reply => reply.VoterIds)
            .ShouldBe(voters, ignoreOrder: true);
    }
}