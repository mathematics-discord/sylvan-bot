using System.Net;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Features.Tickets;

namespace SylvanBot.Tests.Features.Tickets;

public sealed class TicketTests
{
    [TestCase(HttpStatusCode.Forbidden, true)]
    [TestCase(HttpStatusCode.NotFound, true)]
    [TestCase(HttpStatusCode.TooManyRequests, true)]
    [TestCase(HttpStatusCode.RequestTimeout, false)]
    [TestCase(HttpStatusCode.BadGateway, false)]
    public void PublicationRefusalDistinguishesAnUnknownSendOutcome(HttpStatusCode status, bool refused) =>
        TicketPublisher.IsRefusal(status).ShouldBe(refused);

    [Test]
    public void CompleteStaffReversal_RepeatedConfirmation_RetainsRequesterOnce()
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Ban);
        DateTimeOffset timestamp = DateTimeOffset.UtcNow;

        // Act
        var previousVersion = ticket.Version;
        ticket.CompleteStaffReversal(moderatorId: 42, timestamp);
        ticket.CompleteStaffReversal(moderatorId: 99, timestamp.AddMinutes(1));
        ticket.End(TicketStatus.Reverted);

        // Assert
        ticket.Version.ShouldBe(previousVersion + 1);
        ticket.Status.ShouldBe(TicketStatus.Reverted);
        ticket.ModificationHistory.Count.ShouldBe(1);
        ticket.ModificationHistory[0].Timestamp.ShouldBe(timestamp);
        ticket.ModificationHistory[0].ModeratorId.ShouldBe(42UL);
    }

    [Test]
    public void RequireEdit_SecondEditorMustReopenAfterFirstSaves()
    {
        Ticket ticket = Create(TicketAction.Ban);
        TicketActor first = new TicketActor(GuildId: 1, UserId: 3, IsAdministrator: true, CanTimeoutMembers: false);
        TicketActor second = first with { UserId = 4 };
        var version = ticket.Version;
        ticket.RequireEdit(first, version);
        ticket.RequireEdit(second, version);

        ticket.SetComment("First correction", first.UserId);

        Should.Throw<BotCommandException>(() => ticket.RequireEdit(second, version));
        ticket.RequireEdit(second, ticket.Version);
        ticket.Comment.ShouldBe("First correction");
    }

    [Test]
    public void ValidateEdit_MaximumSecondsCannotClearAFiniteBan()
    {
        Ticket ticket = Create(TicketAction.Ban);
        ticket.SetDuration(3600, moderatorId: 3);
        TicketDetails details = TicketDetails.ParseFields("9223372036854775807 seconds", "reason");

        Should.Throw<BotCommandException>(() => ticket.ValidateEdit(details));
        ticket.DurationSeconds.ShouldBe(3600);
    }

    [Test]
    public void Initialise_NoteAtCommentLimit_PreservesComment()
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Note);
        var comment = new string(c: 'a', Ticket.CommentLimit);

        // Act
        ticket.Initialise(comment, seconds: null);

        // Assert
        ticket.Comment.ShouldBe(comment);
        ticket.Complete.ShouldBeTrue();
        ticket.Status.ShouldBe(TicketStatus.NotApplicable);
    }

    [Test]
    [Combinatorial]
    public void SetHidden_ActiveRestriction_RejectsVisibilityChange(
        [Values(TicketAction.Ban, TicketAction.Timeout, TicketAction.VoiceMute, TicketAction.VoiceDeafen, TicketAction.Role)]
        TicketAction action,
        [Values]
        bool pendingOperation)
    {
        // Arrange
        Ticket ticket = Create(action);

        TicketOperation? pending = pendingOperation
            ? new TicketOperation
            {
                Kind = action == TicketAction.Ban ? TicketOperationKind.RemoveBan : TicketOperationKind.SetTimeoutExpiry,
                ExpiryUtc = DateTimeOffset.UtcNow,
            }
            : null;

        ticket.Pending = pending;
        DateTimeOffset? expiry = ticket.ExpiresAtUtc;
        var version = ticket.Version;
        TicketActor actor = new TicketActor(GuildId: 1, UserId: 3, IsAdministrator: true, CanTimeoutMembers: false);

        // Act
        void Act()
        {
            ticket.SetHidden(actor, ticket.Version, hidden: true);
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
        ticket.Hidden.ShouldBeFalse();
        ticket.Status.ShouldBe(TicketStatus.Active);
        ticket.Version.ShouldBe(version);
        ticket.ExpiresAtUtc.ShouldBe(expiry);
        ticket.Pending.ShouldBeSameAs(pending);
        ticket.ModificationHistory.ShouldBeEmpty();
    }

    [TestCase(TicketAction.Ban)]
    [TestCase(TicketAction.Timeout)]
    [TestCase(TicketAction.VoiceMute)]
    [TestCase(TicketAction.VoiceDeafen)]
    [TestCase(TicketAction.Role)]
    public void SetHidden_RevertedRestriction_HidesRecord(TicketAction action)
    {
        // Arrange
        Ticket ticket = Create(action);
        TicketActor actor = new TicketActor(GuildId: 1, UserId: 3, IsAdministrator: true, CanTimeoutMembers: false);
        ticket.End(TicketStatus.Reverted);

        // Act
        ticket.SetHidden(actor, ticket.Version, hidden: true);

        // Assert
        ticket.Hidden.ShouldBeTrue();
        ticket.Status.ShouldBe(TicketStatus.Reverted);
        ticket.ModificationHistory[^1].Action.ShouldBe(TicketHistoryAction.Hidden);
    }

    [TestCase(TicketAction.Ban)]
    [TestCase(TicketAction.Timeout)]
    [TestCase(TicketAction.VoiceMute)]
    [TestCase(TicketAction.VoiceDeafen)]
    [TestCase(TicketAction.Role)]
    public void SetHidden_RestoringEndedAction_ChangesOnlyVisibility(TicketAction action)
    {
        // Arrange
        Ticket ticket = Create(action);
        TicketActor actor = new TicketActor(GuildId: 1, UserId: 3, IsAdministrator: true, CanTimeoutMembers: false);
        ticket.End(TicketStatus.Reverted);
        ticket.SetHidden(actor, ticket.Version, hidden: true);

        // Act
        ticket.SetHidden(actor, ticket.Version, hidden: false);

        // Assert
        ticket.Hidden.ShouldBeFalse();
        ticket.Status.ShouldBe(TicketStatus.Reverted);
        ticket.Pending.ShouldBeNull();
    }

    [TestCase("permanent", "Replacement")]
    [TestCase("10000 years", "Replacement")]
    public void ValidateEdit_InvalidCombinedTimeoutEdit_PreservesAllFields(string duration, string comment)
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Timeout);
        TicketDetails details = TicketDetails.ParseFields(duration, comment);
        var version = ticket.Version;

        // Act
        void Act()
        {
            ticket.ValidateEdit(details);
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
        ticket.Comment.ShouldBe("reason");
        ticket.DurationSeconds.ShouldBe(3600);
        ticket.Version.ShouldBe(version);
        ticket.Pending.ShouldBeNull();
        ticket.ModificationHistory.ShouldBeEmpty();
    }

    [TestCase(1)]
    [TestCase(137)]
    [TestCase(93751)]
    public void ValidateEdit_ArbitraryTimeoutDuration_AcceptsWithoutClamping(long seconds)
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Timeout);
        TicketDetails details = new TicketDetails(new TicketDurationEdit.Set(seconds), null);

        // Act
        var comment = ticket.ValidateEdit(details);

        // Assert
        comment.ShouldBe("reason");
        details.TimeoutExpiry(ticket.CreatedAtUtc).ShouldBe(ticket.CreatedAtUtc.AddSeconds(seconds));
    }

    [Test]
    public void ValidateEdit_AppendExceedsLimit_PreservesComment()
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Note);
        ticket.Initialise(new string(c: 'a', Ticket.CommentLimit - 1), seconds: null);

        Should.Throw<BotCommandException>(() => ticket.AppendComment("b", 3));
        ticket.Comment.Length.ShouldBe(Ticket.CommentLimit - 1);
    }

    [Test]
    public void Complete_ReminderExemptWithoutComment_RemainsIncomplete()
    {
        // Arrange
        Ticket ticket = new Ticket
        {
            GuildId = 1,
            Number = 1,
            SubjectUserId = 2,
            ModeratorUserId = 3,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Action = TicketAction.Ban,
            ReminderExempt = true,
        };

        // Act
        ticket.Initialise(" ", seconds: null);

        // Assert
        ticket.ReminderExempt.ShouldBeTrue();
        ticket.Complete.ShouldBeFalse();
    }

    [TestCase(TicketStatus.Expired)]
    [TestCase(TicketStatus.Reverted)]
    public void End_MissingComment_RemainsIncomplete(string status)
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Timeout);
        ticket.Initialise("", seconds: 3600);

        // Act
        ticket.End(status);

        // Assert
        ticket.Status.ShouldBe(status);
        ticket.Complete.ShouldBeFalse();
    }

    [Test]
    public void ValidateEdit_DefaultUnion_RejectsMissingChoice()
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Ban);
        TicketDetails details = TicketDetails.ParseFields(duration: null, comment: null) with { Duration = default };

        // Act
        void Act()
        {
            ticket.ValidateEdit(details);
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
        Should.Throw<BotCommandException>(() => new TicketDetails(duration: default, null));
    }

    [TestCase(TicketStatus.Expired)]
    [TestCase(TicketStatus.Reverted)]
    public void End_LifecycleChange_UpdatesStateWithoutModificationHistory(string status)
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Timeout);
        var version = ticket.Version;

        // Act
        ticket.End(status);

        // Assert
        ticket.Status.ShouldBe(status);
        ticket.Version.ShouldBe(version + 1);
        ticket.ModificationHistory.ShouldBeEmpty();
    }

    [Test]
    public void AdvanceVersion_LeavesModificationHistoryUnchanged()
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Timeout);
        var version = ticket.Version;

        // Act
        ticket.AdvanceVersion();

        // Assert
        ticket.Version.ShouldBe(version + 1);
        ticket.ModificationHistory.ShouldBeEmpty();
    }

    [TestCase(arg1: 60, "0.00:01:00")]
    [TestCase(arg1: 90061, "1.01:01:01")]
    [TestCase(arg1: 172800, "2.00:00:00")]
    public void SetDuration_FiniteDuration_FormatsHistoryAsDaysAndTime(long seconds, string expected)
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Ban);

        // Act
        ticket.SetDuration(seconds, moderatorId: 4);

        // Assert
        TicketPresentation.FormatHistory(ticket.ModificationHistory[^1]).ShouldNotBeNull().ShouldContain($"set duration to {expected} at ");
    }

    [Test]
    public void SetDuration_SystemChange_PreservesModeratorHistory()
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Timeout);
        ticket.SetDuration(seconds: 600, moderatorId: 4);
        var version = ticket.Version;
        TicketHistoryEntry history = ticket.ModificationHistory.ShouldHaveSingleItem();

        // Act
        ticket.SetDuration(seconds: 300, moderatorId: null);

        // Assert
        ticket.DurationSeconds.ShouldBe(300);
        ticket.Version.ShouldBe(version + 1);
        ticket.ModificationHistory.ShouldHaveSingleItem().ShouldBeSameAs(history);
        history.DurationSeconds.ShouldBe(600);
    }

    [TestCase(arg1: 0UL, arg2: 2UL, arg3: 3UL)]
    [TestCase(arg1: 1UL, arg2: 0UL, arg3: 3UL)]
    [TestCase(arg1: 1UL, arg2: 2UL, arg3: 0UL)]
    public void Initialise_MissingIdentity_RejectsCreation(ulong guild, ulong subject, ulong moderator)
    {
        // Arrange
        Ticket ticket = new Ticket { GuildId = guild, Number = 1, SubjectUserId = subject, ModeratorUserId = moderator };

        // Act
        void Act()
        {
            ticket.Initialise("reason", seconds: null);
        }

        // Assert
        Should.Throw<ArgumentOutOfRangeException>(Act);
    }

    [TestCase(TicketAction.VoiceMute)]
    [TestCase(TicketAction.VoiceDeafen)]
    [TestCase(TicketAction.Role)]
    public void ValidateEdit_ReversibleAction_AcceptsPermanentAndFiniteDuration(TicketAction action)
    {
        // Arrange
        Ticket ticket = Create(action);

        // Act
        var finite = ticket.ValidateEdit(TicketDetails.ParseFields("1 hour", comment: null));
        var permanent = ticket.ValidateEdit(TicketDetails.ParseFields("permanent", comment: null));

        // Assert
        finite.ShouldBe("reason");
        permanent.ShouldBe("reason");
    }

    [Test]
    public void ValidateEdit_Kick_RejectsDuration()
    {
        // Arrange
        Ticket ticket = Create(TicketAction.Kick);

        // Act
        void Act()
        {
            ticket.ValidateEdit(TicketDetails.ParseFields("1 hour", comment: null));
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
        ticket.Status.ShouldBe(TicketStatus.Applied);
    }

    [TestCase(TicketAction.Ban, arg2: true)]
    [TestCase(TicketAction.Timeout, arg2: true)]
    [TestCase(TicketAction.Kick, arg2: true)]
    [TestCase(TicketAction.VoiceMute, arg2: true)]
    [TestCase(TicketAction.VoiceDeafen, arg2: true)]
    [TestCase(TicketAction.Role, arg2: true)]
    public void Initialise_CompleteAuditTicket_QueuesInitialPromptForHumanActions(TicketAction action, bool expected)
    {
        // Arrange
        Ticket ticket = new Ticket
        {
            GuildId = 1,
            Number = 1,
            SubjectUserId = 2,
            ModeratorUserId = 3,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Action = action,
            SourceAuditId = 10,
        };

        // Act
        ticket.Initialise("audit reason", action == TicketAction.Timeout ? 604800 : null);

        // Assert
        ticket.Complete.ShouldBeTrue();
        ticket.InitialPromptPending.ShouldBe(expected);
    }

    [TestCase(TicketAction.Ban)]
    [TestCase(TicketAction.Timeout)]
    public void Initialise_AutomatedAuditTicket_DoesNotPromptBot(TicketAction action)
    {
        // Arrange
        Ticket ticket = new Ticket
        {
            GuildId = 1,
            Number = 1,
            SubjectUserId = 2,
            ModeratorUserId = 3,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Action = action,
            SourceAuditId = 10,
            ReminderExempt = true,
        };

        // Act
        ticket.Initialise("automated audit reason", action == TicketAction.Timeout ? 604800 : null);

        // Assert
        ticket.InitialPromptPending.ShouldBeFalse();
    }

    internal static Ticket Create(TicketAction action, bool canReview = false)
    {
        Ticket ticket = new Ticket
        {
            GuildId = 1,
            Number = 1,
            SubjectUserId = 2,
            ModeratorUserId = 3,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Action = action,
        };

        ticket.Initialise("reason", action == TicketAction.Timeout ? 3600 : null);

        ticket.AcceptCreation(canReview);
        return ticket;
    }
}