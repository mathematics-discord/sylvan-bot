using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Features.Tickets;

namespace SylvanBot.Tests.Features.Tickets;

public sealed class TicketAuditReaderTests
{
    [TestCase(999UL, 22, "Automatic action: message matches pattern 240", true)]
    [TestCase(999UL, 24, "Automatic action: message matches pattern 240", true)]
    [TestCase(999UL, 22, "Automod ban rule 240; automod operation 123", true)]
    [TestCase(999UL, 22, "Permanent, Automatic image-burst spam detection: 4 channels", false)]
    [TestCase(456UL, 22, "Automatic action: message matches pattern 240", false)]
    [TestCase(999UL, 24, "Sylvan ticket 42; operation 70560841-61c9-40d8-abbb-2cbd50bdc819", false)]
    public void Read_ApprovalRequirement_DistinguishesSylvanAutomodFromOtherActions(ulong moderator, int action, string reason, bool expected)
    {
        // Arrange
        using JsonDocument document = JsonDocument.Parse(
            JsonSerializer.Serialize(
                new
                {
                    id = "1430000000000000000",
                    action_type = action,
                    target_id = "123",
                    user_id = moderator.ToString(CultureInfo.InvariantCulture),
                    reason,
                    changes = new[] { new { key = "communication_disabled_until", new_value = "2026-11-11T00:00:00Z" } },
                }));

        using JsonDocument page = JsonDocument.Parse("""{"users":[{"id":"456","bot":true}]}""");
        TicketAuditReader reader = new TicketAuditReader(page.RootElement, []);

        // Act
        ModerationAuditChange observation = reader
            .Read(guildId: 1, document.RootElement, ownBotId: 999)
            .Single();

        // Assert
        observation.RequiresApproval.ShouldBe(expected);
    }

    [TestCase(20, 1)]
    [TestCase(22, 1)]
    [TestCase(23, 1)]
    [TestCase(24, 3)]
    [TestCase(25, 2)]
    public void Read_ExcludedBot_SkipsEveryChangeOnTheEntry(int action, int count)
    {
        using JsonDocument page = JsonDocument.Parse(
            """
            {"users":[{"id":"456","username":"FableOwl","bot":true}]}
            """);
        using JsonDocument entry = JsonDocument.Parse(
            $$"""
            {"id":"1430000000000000000","action_type":{{action}},"target_id":"123","user_id":"456",
             "changes":[{"key":"communication_disabled_until","old_value":"2026-11-01T00:00:00Z","new_value":null},
                        {"key":"mute","new_value":true},{"key":"deaf","old_value":true},
                        {"key":"$add","new_value":[{"id":"10"}]},{"key":"$remove","new_value":[{"id":"20"}]}]}
            """);
        TicketAuditReader normal = new TicketAuditReader(page.RootElement, []);
        TicketAuditReader filtered = new TicketAuditReader(page.RootElement, ["SilverBadger", "fAbLeOwL"]);

        normal.Read(guildId: 1, entry.RootElement, ownBotId: 999).Length.ShouldBe(count);
        filtered.Read(guildId: 1, entry.RootElement, ownBotId: 999).ShouldBeEmpty();
    }

    [TestCase(301UL, false)]
    [TestCase(302UL, false)]
    [TestCase(303UL, true)]
    [TestCase(304UL, true)]
    [TestCase(305UL, false)]
    public void Read_MatchesOnlyActualBotUsernamesOnTheSamePage(ulong actor, bool isBot)
    {
        using JsonDocument page = JsonDocument.Parse(
            """
            {"users":[{"id":"301","username":"FableOwl","bot":false},
                      {"id":"302","username":"FableOwl"},
                      {"id":"303","username":"FableOwlTwo","global_name":"FableOwl","bot":true},
                      {"id":"304","bot":true},
                      {"id":"123","username":"FableOwl","bot":true},
                      {"id":"678","username":"fableowl","bot":true}]}
            """);
        TicketAuditReader reader = new TicketAuditReader(page.RootElement, ["FableOwl"]);

        ImmutableArray<ModerationAuditChange> ReadKick(ulong executor)
        {
            using JsonDocument entry = JsonDocument.Parse(
                $$"""
                {"id":"1430000000000000000","action_type":20,"target_id":"123","user_id":"{{executor}}"}
                """);

            return reader.Read(guildId: 1, entry.RootElement, ownBotId: 999);
        }

        ReadKick(678).ShouldBeEmpty();
        ModerationAuditChange accepted = ReadKick(actor)
            .Single();
        accepted.ModeratorIsBot.ShouldBe(isBot);
        reader.ExcludedCount.ShouldBe(1);
    }

    [Test]
    public void Read_UncachedUsers_PreservesRawIdentities()
    {
        // Arrange
        using JsonDocument document = JsonDocument.Parse(
            """
            {"id":"1430000000000000000","action_type":22,"target_id":"123","user_id":"456"}
            """);

        // Act
        ImmutableArray<ModerationAuditChange> result = ReadEntry(document.RootElement);

        // Assert
        result.Length.ShouldBe(1);
        result[0].SubjectUserId.ShouldBe(123UL);
        result[0].ModeratorUserId.ShouldBe(456UL);
        result[0].Reason.ShouldBeEmpty();
    }

    [TestCase("target_id")]
    [TestCase("user_id")]
    public void Read_MissingIdentity_ThrowsWithFieldName(string field)
    {
        // Arrange
        Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["id"] = "1430000000000000000", ["action_type"] = 22, ["target_id"] = "123", ["user_id"] = "456",
        };

        values.Remove(field);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(values));

        // Act
        void Act()
        {
            ReadEntry(document.RootElement);
        }

        // Assert
        Should.Throw<InvalidDataException>(Act).Message.ShouldContain(field);
    }

    [Test]
    public void Read_RemovedTimeout_UsesExplicitNoTimeoutState()
    {
        // Arrange
        using JsonDocument document = JsonDocument.Parse(
            """
            {"id":"1430000000000000000","action_type":24,"target_id":"123","user_id":"456",
             "changes":[{"key":"communication_disabled_until","old_value":"2026-11-01T00:00:00Z","new_value":null}]}
            """);

        // Act
        ImmutableArray<ModerationAuditChange> result = ReadEntry(document.RootElement);

        // Assert
        result[0].Removed.ShouldBeTrue();
        result[0].Timeout.HasValue.ShouldBeFalse();
        result[0].CreatesTicket.ShouldBeFalse();
    }

    [Test]
    public void Read_SimultaneousVoiceChanges_PreservesBothActions()
    {
        // Arrange
        using JsonDocument document = JsonDocument.Parse(
            """
            {"id":"1430000000000000000","action_type":24,"target_id":"123","user_id":"456",
             "changes":[{"key":"mute","old_value":false,"new_value":true},
                        {"key":"deaf","old_value":true,"new_value":false},
                        {"key":"nick","new_value":"different"}]}
            """);

        // Act
        ImmutableArray<ModerationAuditChange> result = ReadEntry(document.RootElement);

        // Assert
        result.Length.ShouldBe(2);
        result[0].Action.ShouldBe(TicketAction.VoiceMute);
        result[0].CreatesTicket.ShouldBeTrue();
        result[1].Action.ShouldBe(TicketAction.VoiceDeafen);
        result[1].Removed.ShouldBeTrue();
    }

    [Test]
    public void Read_MultipleRoleChanges_PreservesEachRoleAndDirection()
    {
        // Arrange
        using JsonDocument document = JsonDocument.Parse(
            """
            {"id":"1430000000000000000","action_type":25,"target_id":"123","user_id":"456",
             "changes":[{"key":"$add","new_value":[{"id":"10"},{"id":"20"}]},
                        {"key":"$remove","new_value":[{"id":"30"}]}]}
            """);

        // Act
        ImmutableArray<ModerationAuditChange> result = ReadEntry(document.RootElement);

        // Assert
        result.Length.ShouldBe(3);
        result[0].RoleId.ShouldBe(10UL);
        result[1].RoleId.ShouldBe(20UL);
        result[2].RoleId.ShouldBe(30UL);
        result[2].CreatesTicket.ShouldBeFalse();
    }

    [TestCase(arg1: 999UL, arg2: 42L)]
    [TestCase(arg1: 456UL, arg2: null)]
    public void Read_RestorationReason_TrustsOnlyOwnBot(ulong moderator, long? expected)
    {
        // Arrange
        using JsonDocument document = JsonDocument.Parse(
            $$"""
              {"id":"1430000000000000000","action_type":25,"target_id":"123","user_id":"{{
                  moderator
              }}",
               "reason":"Role persistence; ticket 42","changes":[{"key":"$add","new_value":[{"id":"10"}]}]}
              """);

        // Act
        ImmutableArray<ModerationAuditChange> result = ReadEntry(document.RootElement);

        // Assert
        result[0].RestoredTicketNumber.ShouldBe(expected);
    }

    [Test]
    public void Read_SelfVoiceAndUnrelatedChanges_CreatesNothing()
    {
        // Arrange
        using JsonDocument document = JsonDocument.Parse(
            """
            {"id":"1430000000000000000","action_type":24,"target_id":"123","user_id":"456",
             "changes":[{"key":"self_mute","new_value":true},{"key":"nick","new_value":"name"}]}
            """);

        // Act
        ImmutableArray<ModerationAuditChange> result = ReadEntry(document.RootElement);

        // Assert
        result.ShouldBeEmpty();
    }

    private static ImmutableArray<ModerationAuditChange> ReadEntry(JsonElement entry)
    {
        using JsonDocument page = JsonDocument.Parse("{}");
        TicketAuditReader reader = new TicketAuditReader(page.RootElement, []);
        return reader.Read(guildId: 1, entry, ownBotId: 999);
    }
}