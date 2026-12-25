using SylvanBot.Application.Features.Automod;

namespace SylvanBot.Tests.Features.Automod;

public sealed class AutomodMatcherTests
{
    [TestCase("HELLO!", true)]
    [TestCase("say hello there", true)]
    [TestCase("helloworld", false)]
    [TestCase("ahello", false)]
    public void Match_Word_UsesBoundariesAndIgnoresCase(string text, bool expected)
    {
        // Arrange
        AutomodRule rule = new AutomodRule { Id = 1, Pattern = "hello" };
        AutomodMatcher matcher = new AutomodMatcher([rule]);

        // Act
        AutomodMatchResult result = matcher.Match(text);

        // Assert
        result.Match.HasValue.ShouldBe(expected);
        result.TimedOutRuleIds.ShouldBeEmpty();
    }

    [Test]
    public void Match_WordWithRegexCharacters_TreatsThemLiterally()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher([new AutomodRule { Id = 1, Pattern = "a.b" }]);

        // Act / Assert
        matcher.Match("A.B").Match.HasValue.ShouldBeTrue();
        matcher.Match("axb").Match.HasValue.ShouldBeFalse();
    }

    [TestCase("note", AutomodAction.Note)]
    [TestCase("note delete", AutomodAction.Delete)]
    [TestCase("note delete mute", AutomodAction.Mute)]
    [TestCase("note delete mute ban", AutomodAction.Ban)]
    public void Match_MixedActions_PrioritisesActionOverPositionAndId(string text, AutomodAction expected)
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher(
        [
            new AutomodRule { Id = 1, Pattern = "note", Action = AutomodAction.Note },
            new AutomodRule { Id = 2, Pattern = "delete", Action = AutomodAction.Delete },
            new AutomodRule { Id = 3, Pattern = "mute", Action = AutomodAction.Mute, DurationSeconds = 600 },
            new AutomodRule { Id = 4, Pattern = "ban", Action = AutomodAction.Ban },
        ]);

        // Act / Assert
        matcher.Match(text).Match.Value.Rule.Action.ShouldBe(expected);
    }

    [Test]
    public void Match_SameAction_SelectsEarliestPositionThenLowestId()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher(
        [
            new AutomodRule { Id = 1, Pattern = "later" },
            new AutomodRule { Id = 9, Pattern = "first" },
            new AutomodRule { Id = 4, Pattern = "first" },
        ]);

        // Act
        AutomodMatchResult result = matcher.Match("first, later");

        // Assert
        result.Match.Value.Rule.Id.ShouldBe(4);
        result.Match.Value.Reason.ShouldStartWith("Automatic action: message matches pattern 4\n");
    }

    [Test]
    public void Match_IndependentRegexes_PreservesBackreferencesAndCaseMatching()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher(
        [
            new AutomodRule { Id = 1, Pattern = "(x)\\1", MatchType = AutomodMatchType.Regex },
            new AutomodRule { Id = 2, Pattern = "(ab)\\1", MatchType = AutomodMatchType.Regex },
        ]);

        // Act
        AutomodMatchResult result = matcher.Match("ABab");

        // Assert
        result.Match.Value.Rule.Id.ShouldBe(2);
    }

    [Test]
    public void Match_NoMatchingRule_ReturnsNoMatch()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher([new AutomodRule { Id = 1, Pattern = "hello" }]);

        // Act / Assert
        matcher.Match("goodbye").Match.HasValue.ShouldBeFalse();
        new AutomodMatcher([]).Match("hello").Match.HasValue.ShouldBeFalse();
    }

    [Test]
    public void Match_Invite_UsesLegacyReasonText()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher([new AutomodRule { Id = 240, Pattern = @"discord\.gg/\w+", MatchType = AutomodMatchType.Regex }]);

        // Act
        AutomodMatchResult result = matcher.Match("discord.gg/MC57wTZPaN");

        // Assert
        result.Match.Value.Reason.ShouldBe("Automatic action: message matches pattern 240\n`discord.gg/MC57wTZPaN`");
    }

    [Test]
    public void Match_MultilineMessage_PreservesContextOnOneLine()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher([new AutomodRule { Id = 1, Pattern = "hello" }]);

        // Act
        AutomodMatchResult result = matcher.Match("before\n\t hello  \r\nafter");

        // Assert
        result.Match.Value.Reason.ShouldBe("Automatic action: message matches pattern 1\n`before hello after`");
    }

    [TestCase(0)]
    [TestCase(500)]
    [TestCase(1000)]
    public void Match_LongMessage_RetainsContextAroundSelectedMatch(int position)
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher([new AutomodRule { Id = 1, Pattern = "hello", MatchType = AutomodMatchType.Regex }]);
        string text = new string('x', position) + "hello" + new string('y', 1000 - position);

        // Act
        AutomodMatchResult result = matcher.Match(text);

        // Assert
        result.Match.Value.Reason.ShouldContain("hello");
        result.Match.Value.Reason.ShouldContain("...");
        result.Match.Value.Reason.Length.ShouldBeLessThanOrEqualTo(440);
    }

    [Test]
    public void Match_LaterTemporaryBan_KeepsWinningRuleAndCentresExcerptOnItsMatch()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher(
        [
            new AutomodRule { Id = 1, Pattern = "mute", Action = AutomodAction.Mute, DurationSeconds = 600 },
            new AutomodRule
            {
                Id = 9,
                Pattern = @"ban-\d+",
                MatchType = AutomodMatchType.Regex,
                Action = AutomodAction.Ban,
                DurationSeconds = 60
            },
        ]);

        string text = "mute " + new string('x', 600) + "BAN-1234" + new string('y', 600);

        // Act
        AutomodMatch match = matcher.Match(text).Match.Value;

        // Assert
        match.Rule.Id.ShouldBe(9);
        match.Rule.Action.ShouldBe(AutomodAction.Ban);
        match.Rule.DurationSeconds.ShouldBe(60);
        string excerpt = new string('x', 188) + "BAN-1234" + new string('y', 188);
        match.Reason.ShouldBe($"Automatic action: message matches pattern 9\n`...{excerpt}...`");
    }

    [Test]
    public void Match_BacktickHeavyMessage_KeepsReasonBoundedAndCodeDelimited()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher([new AutomodRule { Id = 1, Pattern = "hello" }]);

        // Act
        AutomodMatchResult result = matcher.Match("hello " + new string('`', 380));

        // Assert
        string context = result.Match.Value.Reason.Split('\n')[1];
        context.ShouldStartWith("`` ");
        context.ShouldEndWith(" ``");
        context[2..^2].ShouldNotContain("``");
        result.Match.Value.Reason.Length.ShouldBeLessThanOrEqualTo(512);
    }

    [Test]
    public void Match_RuleTimesOut_ReportsIdAndContinuesMatching()
    {
        // Arrange
        AutomodMatcher matcher = new AutomodMatcher(
        [
            new AutomodRule { Id = 1, Pattern = "^(a+)+$", MatchType = AutomodMatchType.Regex, Action = AutomodAction.Ban },
            new AutomodRule
            {
                Id = 3,
                Pattern = "a",
                MatchType = AutomodMatchType.Regex,
                Action = AutomodAction.Mute,
                DurationSeconds = 60
            },
            new AutomodRule { Id = 2, Pattern = "a", MatchType = AutomodMatchType.Regex, Action = AutomodAction.Delete },
        ]);

        string text = new string('a', 50000) + "!";

        // Act
        AutomodMatchResult result = matcher.Match(text);

        // Assert
        result.Match.Value.Rule.Id.ShouldBe(3);
        result.TimedOutRuleIds.ShouldBe(new long[] { 1 });
    }
}