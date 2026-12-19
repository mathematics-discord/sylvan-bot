using SylvanBot.Application.Features.Automod;

namespace SylvanBot.Tests.Features.Automod;

public sealed class AutomodConfigurationTests
{
    [Test]
    public void Construct_EmptyConfiguration_HasNoMatchOrExemptions()
    {
        // Act
        AutomodConfiguration configuration = new AutomodConfiguration([], []);

        // Assert
        configuration.Matcher.Match("hello").Match.HasValue.ShouldBeFalse();
        configuration.ExemptRoleIds.ShouldBeEmpty();
    }

    [Test]
    public void Construct_ExemptionsOnly_OwnsRoleIds()
    {
        // Arrange
        List<ulong> roles = [1, 1, 2];
        AutomodConfiguration configuration = new AutomodConfiguration([], roles);

        // Act
        roles.Clear();

        // Assert
        configuration.ExemptRoleIds.SetEquals([1UL, 2UL]).ShouldBeTrue();
        configuration.Matcher.Match("hello").Match.HasValue.ShouldBeFalse();
    }

    [Test]
    public void Construct_Rules_OwnsIndependentRuleInstances()
    {
        // Arrange
        AutomodRule rule = new AutomodRule
        {
            Id = 7,
            GuildId = 3,
            Pattern = "hello",
            Action = AutomodAction.Ban,
            DurationSeconds = 60
        };

        List<AutomodRule> rules = [rule];
        AutomodConfiguration configuration = new AutomodConfiguration(rules, []);

        // Act
        rules.Clear();
        AutomodRule match = configuration.Matcher.Match("hello").Match.Value.Rule;

        // Assert
        ReferenceEquals(match, rule).ShouldBeFalse();
        match.Id.ShouldBe(7);
        match.GuildId.ShouldBe(3UL);
        match.Action.ShouldBe(AutomodAction.Ban);
        match.DurationSeconds.ShouldBe(60);
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("[")]
    [TestCase("a*")]
    public void Construct_InvalidStoredPattern_RejectsConfiguration(string pattern)
    {
        // Arrange
        AutomodRule rule = new AutomodRule { Id = 7, GuildId = 3, Pattern = pattern, MatchType = AutomodMatchType.Regex };

        // Act
        FormatException error = Should.Throw<FormatException>(() => new AutomodConfiguration([rule], []));

        // Assert
        error.Message.ShouldContain("rule 7");
        error.Message.ShouldContain("guild 3");
    }

    [TestCase(AutomodAction.Delete)]
    [TestCase(AutomodAction.Note)]
    [TestCase(AutomodAction.Mute)]
    [TestCase(AutomodAction.Ban)]
    public void Match_DisabledAction_DoesNotSelectItsRules(AutomodAction action)
    {
        // Arrange
        AutomodRule rule = new AutomodRule { Id = 1, Pattern = "hello", Action = action };
        AutomodConfiguration configuration = new AutomodConfiguration([rule], [], [action]);

        // Act
        AutomodMatchResult result = configuration.Matcher.Match("hello");

        // Assert
        result.Match.HasValue.ShouldBeFalse();
    }

    [Test]
    public void Match_DisabledEarlierRule_SelectsEnabledAction()
    {
        // Arrange
        AutomodRule deletion = new AutomodRule { Id = 1, Pattern = "first", Action = AutomodAction.Delete };
        AutomodRule mute = new AutomodRule { Id = 2, Pattern = "later", Action = AutomodAction.Mute, DurationSeconds = 60 };
        AutomodConfiguration configuration = new AutomodConfiguration([deletion, mute], [], [AutomodAction.Delete]);

        // Act
        AutomodMatchResult result = configuration.Matcher.Match("first then later");

        // Assert
        result.Match.Value.Rule.Id.ShouldBe(2);
    }

    [Test]
    public void Match_DisabledBan_SelectsMuteOverEarlierDelete()
    {
        // Arrange
        AutomodRule ban = new AutomodRule { Id = 1, Pattern = "ban", Action = AutomodAction.Ban };
        AutomodRule deletion = new AutomodRule { Id = 2, Pattern = "delete", Action = AutomodAction.Delete };
        AutomodRule mute = new AutomodRule { Id = 3, Pattern = "mute", Action = AutomodAction.Mute, DurationSeconds = 60 };
        AutomodConfiguration configuration = new AutomodConfiguration([ban, deletion, mute], [], [AutomodAction.Ban]);

        // Act
        AutomodMatchResult result = configuration.Matcher.Match("ban delete mute");

        // Assert
        result.Match.Value.Rule.Id.ShouldBe(mute.Id);
    }

    [Test]
    public void Match_ReenabledAction_UsesRetainedRulesAndExemptions()
    {
        // Arrange
        AutomodRule rule = new AutomodRule { Id = 1, Pattern = "hello", Action = AutomodAction.Delete };
        List<AutomodRule> rules = [rule];
        AutomodConfiguration disabled = new AutomodConfiguration(rules, [42UL], [AutomodAction.Delete]);

        // Act
        AutomodConfiguration enabled = new AutomodConfiguration(rules, [42UL], []);

        // Assert
        disabled.Matcher.Match("hello").Match.HasValue.ShouldBeFalse();
        enabled.Matcher.Match("hello").Match.Value.Rule.Id.ShouldBe(1);
        enabled.ExemptRoleIds.ShouldContain(42UL);
        rules.Count.ShouldBe(1);
    }
}