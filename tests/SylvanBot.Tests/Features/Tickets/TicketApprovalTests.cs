using SylvanBot.Application.Features.Tickets;
using SylvanBot.Features.Tickets;

namespace SylvanBot.Tests.Features.Tickets;

public sealed class TicketApprovalTests
{
    [TestCase(TicketStatus.Active, false)]
    [TestCase(TicketStatus.Expired, false)]
    [TestCase(TicketStatus.Reverted, true)]
    public void IsApproved_UnreviewedTicket_OnlyReversalAcceptsIt(string status, bool expected)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Timeout);

        // Act
        ticket.End(status);

        // Assert
        ticket.IsApproved.ShouldBe(expected);
        ticket.ApprovedByUserId.ShouldBeNull();
        ticket.ApprovedAtUtc.ShouldBeNull();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CompleteStaffReversal_HistoricalEdits_PreservesAcceptanceAndReviewer(bool previouslyApproved)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Timeout, canReview: previouslyApproved);
        DateTimeOffset? approvedAt = ticket.ApprovedAtUtc;
        ulong? approvedBy = ticket.ApprovedByUserId;
        DateTimeOffset timestamp = ticket.CreatedAtUtc.AddMinutes(1);

        // Act
        ticket.CompleteStaffReversal(moderatorId: 42, timestamp);
        int reversalVersion = ticket.Version;
        ticket.CompleteStaffReversal(moderatorId: 99, timestamp.AddMinutes(1));
        int repeatedVersion = ticket.Version;

        ticket.SetDuration(seconds: 60, moderatorId: 3);
        ticket.SetComment("Corrected reason", moderatorId: 3);

        // Assert
        ticket.IsApproved.ShouldBeTrue();
        repeatedVersion.ShouldBe(reversalVersion);
        ticket.ApprovedAtUtc.ShouldBe(approvedAt);
        ticket.ApprovedByUserId.ShouldBe(approvedBy);

        int reversalCount = ticket.ModificationHistory
            .Count(entry => entry.Action == TicketHistoryAction.StaffReverted);

        reversalCount.ShouldBe(1);
        ticket.ModificationHistory.ShouldNotContain(entry => entry.Action == TicketHistoryAction.Approved);
    }

    [Test]
    public void Approve_RevertedIncompleteTicket_DoesNotRecordReviewer()
    {
        // Arrange
        Ticket ticket = new Ticket { GuildId = 1, Action = TicketAction.Ban };
        ticket.End(TicketStatus.Reverted);
        int version = ticket.Version;
        TicketActor reviewer = new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false);

        // Act
        ticket.Approve(reviewer, version);

        // Assert
        ticket.IsApproved.ShouldBeTrue();
        ticket.Complete.ShouldBeFalse();
        ticket.Version.ShouldBe(version);
        ticket.ApprovedAtUtc.ShouldBeNull();
        ticket.ApprovedByUserId.ShouldBeNull();
        ticket.ModificationHistory.ShouldBeEmpty();
    }

    [Test]
    public void TryApproveReaction_RevertedTicket_DoesNotRecordReviewer()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        ticket.End(TicketStatus.Reverted);
        ticket.Publications.Add(new TicketPublication { ChannelId = 10, MessageId = 20, Current = true, Revision = ticket.Version });
        int version = ticket.Version;
        TicketActor reviewer = new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false);

        // Act
        bool approved = ticket.TryApproveReaction(reviewer, channelId: 10, messageId: 20);

        // Assert
        approved.ShouldBeFalse();
        ticket.IsApproved.ShouldBeTrue();
        ticket.Version.ShouldBe(version);
        ticket.ApprovedAtUtc.ShouldBeNull();
        ticket.ApprovedByUserId.ShouldBeNull();
        ticket.ModificationHistory.ShouldBeEmpty();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AcceptCreation_ReviewerPermission_DeterminesAcceptance(bool canReview)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);

        // Act
        ticket.AcceptCreation(canReview);

        // Assert
        ticket.ApprovedAtUtc.ShouldBe(canReview ? ticket.CreatedAtUtc : null);
        ticket.ApprovedByUserId.ShouldBe(canReview ? ticket.ModeratorUserId : null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ConfirmTimeoutChange_DurationEdit_UsesReviewerPermission(bool canReview)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Timeout);

        ticket.Approve(
            new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: false, CanTimeoutMembers: false, CanViewAuditLog: true),
            ticket.Version);

        DateTimeOffset? acceptedAt = ticket.ApprovedAtUtc;

        ticket.BeginTimeoutChange(
            new TicketOperation { Kind = TicketOperationKind.SetTimeoutExpiry, ExpiryUtc = ticket.CreatedAtUtc.AddDays(60), RequestedBy = 3 });

        // Act
        ticket.ConfirmTimeoutChange(ticket.CreatedAtUtc, canReview);

        // Assert
        ticket.ApprovedAtUtc.ShouldBe(canReview ? acceptedAt : null);
        ticket.ExpiresAtUtc.ShouldBe(ticket.CreatedAtUtc.AddDays(60));
        ticket.Pending.ShouldBeNull();
    }

    [Test]
    public void ConfirmTimeoutChange_AutomaticNativeRenewal_PreservesApproval()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Timeout);
        ticket.SetDuration(60 * 86400, moderatorId: 3);
        ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version);

        DateTimeOffset? acceptedAt = ticket.ApprovedAtUtc;
        DateTimeOffset now = ticket.CreatedAtUtc.AddDays(21);

        ticket.BeginTimeoutChange(
            new TicketOperation
            {
                Kind = TicketOperationKind.SetTimeoutExpiry,
                ExpiryUtc = ticket.ExpiresAtUtc,
                NativeExpiryUtc = Ticket.NativeTimeoutExpiry(ticket.ExpiresAtUtc!.Value, now),
            });

        // Act
        ticket.ConfirmTimeoutChange(now);

        // Assert
        ticket.ApprovedAtUtc.ShouldBe(acceptedAt);
        ticket.ExpiresAtUtc.ShouldBe(ticket.CreatedAtUtc.AddDays(60));
        ticket.AppliedTimeoutUntilUtc!.Value.ShouldBeLessThan(ticket.ExpiresAtUtc!.Value);
    }

    [TestCase("✅", arg2: false, arg3: true)]
    [TestCase("✅\uFE0F", arg2: false, arg3: true)]
    [TestCase("👍", arg2: false, arg3: true)]
    [TestCase("ratified", arg2: true, arg3: true)]
    [TestCase("ratified", arg2: false, arg3: false)]
    [TestCase("white_check_mark", arg2: true, arg3: false)]
    [TestCase("thumbsup", arg2: true, arg3: false)]
    [TestCase("❌", arg2: false, arg3: false)]
    public void IsApprovalEmoji_OnlyRequestedEmoji_AcceptsReaction(string name, bool custom, bool expected)
    {
        // Arrange
        // Act
        bool accepted = TicketReactionGatewayHandler.IsApprovalEmoji(name, custom);

        // Assert
        accepted.ShouldBe(expected);
    }

    [Test]
    public void TryApproveReaction_CurrentMessage_RecordsReviewer()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        ticket.Publications.Add(new TicketPublication { ChannelId = 10, MessageId = 20, Current = true, Revision = ticket.Version });
        TicketActor first = new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: false, CanTimeoutMembers: false, CanViewAuditLog: true);

        // Act
        bool approved = ticket.TryApproveReaction(first, channelId: 10, messageId: 20);

        // Assert
        approved.ShouldBeTrue();
        ticket.ApprovedByUserId.ShouldBe(4UL);
        ticket.ModificationHistory.ShouldHaveSingleItem().Action.ShouldBe(TicketHistoryAction.Approved);
    }

    [TestCase(10UL, 20UL, false, false)]
    [TestCase(10UL, 20UL, true, true)]
    [TestCase(10UL, 21UL, true, false)]
    [TestCase(11UL, 20UL, true, false)]
    public void TryApproveReaction_OldOrDifferentMessage_DoesNothing(ulong channel, ulong message, bool current, bool removed)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        ticket.Publications.Add(new TicketPublication { ChannelId = 10, MessageId = 20, Current = current, Removed = removed });

        TicketActor reviewer = new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false);

        // Act
        bool approved = ticket.TryApproveReaction(reviewer, channel, message);

        // Assert
        approved.ShouldBeFalse();
        ticket.ApprovedByUserId.ShouldBeNull();
        ticket.ModificationHistory.ShouldBeEmpty();
    }

    [Test]
    public void TryApproveReaction_CommunityModerator_UsesExistingApprovalPermissions()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        ticket.Publications.Add(new TicketPublication { ChannelId = 10, MessageId = 20, Current = true });

        TicketActor moderator = new TicketActor(GuildId: 1, UserId: 3, IsAdministrator: false, CanTimeoutMembers: true, CanBanMembers: true);

        // Act
        void Act()
        {
            ticket.TryApproveReaction(moderator, channelId: 10, messageId: 20);
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
        ticket.ApprovedByUserId.ShouldBeNull();
    }

    [Test]
    public void TryApproveReaction_UnpublishedEdit_RejectsApprovalOfUnseenChanges()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        ticket.Publications.Add(new TicketPublication { ChannelId = 10, MessageId = 20, Current = true, Revision = ticket.Version });
        ticket.SetComment("new reason", moderatorId: 3);

        TicketActor reviewer = new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false);

        // Act
        void Act()
        {
            ticket.TryApproveReaction(reviewer, channelId: 10, messageId: 20);
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
        ticket.ApprovedByUserId.ShouldBeNull();
    }

    [Test]
    public void ReviewLineLinksOnlyTheNumberAndRetainsTheActionAndBothMentions()
    {
        Ticket ticket = new Ticket
        {
            GuildId = 1,
            Number = 42,
            Action = TicketAction.Ban,
            SubjectUserId = 100,
            ModeratorUserId = 200,
        };

        TicketReviewSummary.ReviewLine(ticket, new TicketMessage(ChannelId: 10, MessageId: 20))
            .ShouldBe("- [#42](https://discord.com/channels/1/10/20) - <@100> banned by <@200>");

        TicketReviewSummary.ReviewLine(ticket, Optional<TicketMessage>.None)
            .ShouldBe("- #42 - <@100> banned by <@200>");
    }

    [Test]
    public void AwaitingApproval_ExcludesExistingAppRemovalsWithoutApprovingThem()
    {
        const ulong guild = 268882317391429632;
        const ulong serviceAccount = 1537914523141406832;
        const ulong appAccount = 1587025441649336381;

        static Ticket Record(TicketAction action, ulong actor, ulong subject) => new Ticket
        {
            GuildId = guild,
            Action = action,
            ModeratorUserId = actor,
            SubjectUserId = subject,
            SourceAuditId = 42,
        };

        Ticket removal = Record(TicketAction.Kick, serviceAccount, appAccount);
        Ticket otherActor = Record(TicketAction.Kick, 456, appAccount);
        Ticket otherSubject = Record(TicketAction.Kick, serviceAccount, 123);
        Ticket timeout = Record(TicketAction.Timeout, serviceAccount, appAccount);
        IQueryable<Ticket> pending = new[] { removal, otherActor, otherSubject, timeout }.AsQueryable();

        TicketCoordinator.AwaitingApproval(pending, guild)
            .ToArray()
            .ShouldBe(new[] { otherActor, otherSubject, timeout });

        removal.IsApproved.ShouldBeFalse();
    }

    [Test]
    public void AwaitingApproval_InSameGuild_OmitsAcceptedTicketsAndNotes()
    {
        Ticket live = new Ticket { GuildId = 1, Action = TicketAction.Timeout };
        Ticket archive = new Ticket { GuildId = 1, Action = TicketAction.Ban };

        IQueryable<Ticket> pending = new[]
        {
            archive,
            live,
            new Ticket { GuildId = 1, Action = TicketAction.Note },
            TicketTests.Create(TicketAction.Ban, canReview: true),
            new Ticket { GuildId = 2, Action = TicketAction.Ban },
        }.AsQueryable();

        TicketCoordinator.AwaitingApproval(pending, guildId: 1)
            .ToArray()
            .ShouldBe(new[] { archive, live });
    }

    [Test]
    public void Approve_SeniorReviewer_RecordsAttribution()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        TicketActor reviewer = new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: false, CanTimeoutMembers: false, CanViewAuditLog: true);

        // Act
        ticket.Approve(reviewer, ticket.Version);

        // Assert
        ticket.ApprovedByUserId.ShouldBe(4UL);
        ticket.ApprovedAtUtc.ShouldNotBeNull();
        ticket.Version.ShouldBe(1);

        TicketPresentation.FormatHistory(ticket.ModificationHistory.ShouldHaveSingleItem())
            .ShouldNotBeNull()
            .ShouldStartWith("- <@4> approved at <t:");
    }

    [Test]
    public void Approve_OrdinaryModerator_RejectsApproval()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        TicketActor moderator = new TicketActor(GuildId: 1, UserId: 3, IsAdministrator: false, CanTimeoutMembers: true, CanBanMembers: true);

        // Act
        void Act()
        {
            ticket.Approve(moderator, ticket.Version);
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
        ticket.ApprovedByUserId.ShouldBeNull();
    }

    [Test]
    public void Approve_StaleVersion_RejectsApproval()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);

        // Act
        void Act()
        {
            ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version + 1);
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
    }

    [Test]
    public void Approve_IncompleteOrPending_RejectsApproval([Values] bool pending)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);

        if (pending)

            ticket.Pending = new TicketOperation { Kind = TicketOperationKind.RemoveBan };

        else

            ticket.Initialise("", seconds: null);


        // Act
        void Act()
        {
            ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version);
        }

        // Assert
        Should.Throw<BotCommandException>(Act);
    }

    [Test]
    public void SetComment_ApprovedTicket_PreservesApproval([Values] bool append)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version);

        DateTimeOffset? approvedAt = ticket.ApprovedAtUtc;

        int version = ticket.Version;
        string comment = append ? "reason\nAdditional detail" : "Changed";
        string action = append ? TicketHistoryAction.AppendedComment : TicketHistoryAction.SetComment;

        // Act
        if (append)
            ticket.AppendComment("Additional detail", moderatorId: 3);
        else
            ticket.SetComment(comment, moderatorId: 3);

        // Assert
        ticket.Comment.ShouldBe(comment);
        ticket.ApprovedByUserId.ShouldBe(4UL);
        ticket.ApprovedAtUtc.ShouldBe(approvedAt);
        ticket.Version.ShouldBe(version + 1);
        ticket.ModificationHistory.Count.ShouldBe(2);
        ticket.ModificationHistory[^1].Action.ShouldBe(action);
    }

    [TestCase(TicketAction.Ban, arg2: true)]
    [TestCase(TicketAction.Ban, arg2: false)]
    [TestCase(TicketAction.VoiceMute, arg2: true)]
    [TestCase(TicketAction.VoiceMute, arg2: false)]
    [TestCase(TicketAction.VoiceDeafen, arg2: true)]
    [TestCase(TicketAction.VoiceDeafen, arg2: false)]
    [TestCase(TicketAction.Role, arg2: true)]
    [TestCase(TicketAction.Role, arg2: false)]
    public void SetDuration_ApprovedTicket_UsesEditorPermission(TicketAction action, bool canReview)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(action);
        ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version);
        DateTimeOffset? approvedAt = ticket.ApprovedAtUtc;

        int version = ticket.Version;

        // Act
        ticket.SetDuration(seconds: 60, moderatorId: 3, canReview: canReview);

        // Assert
        ticket.DurationSeconds.ShouldBe(60);
        ticket.ExpiresAtUtc.ShouldBe(ticket.CreatedAtUtc.AddSeconds(60));
        ticket.ApprovedByUserId.ShouldBe(canReview ? 4UL : null);
        ticket.ApprovedAtUtc.ShouldBe(canReview ? approvedAt : null);
        ticket.Version.ShouldBe(version + 1);
        ticket.ModificationHistory.Count.ShouldBe(2);
        ticket.ModificationHistory[^1].Action.ShouldBe(TicketHistoryAction.SetDuration);
    }

    [Test]
    public void BeginTimeoutChange_ApprovedTicket_PreservesApproval()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Timeout);
        ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version);
        DateTimeOffset? approvedAt = ticket.ApprovedAtUtc;

        int version = ticket.Version;

        TicketOperation operation = new TicketOperation
        {
            Kind = TicketOperationKind.SetTimeoutExpiry, ExpiryUtc = ticket.CreatedAtUtc.AddHours(2), RequestedBy = 3,
        };

        // Act
        ticket.BeginTimeoutChange(operation);

        // Assert
        ticket.Pending.ShouldBeSameAs(operation);
        ticket.ApprovedByUserId.ShouldBe(4UL);
        ticket.ApprovedAtUtc.ShouldBe(approvedAt);
        ticket.Version.ShouldBe(version + 1);
        ticket.ModificationHistory.ShouldHaveSingleItem().Action.ShouldBe(TicketHistoryAction.Approved);
    }

    [Test]
    public void TimeoutChange_ConfirmedOrdinaryEdit_RequiresApproval([Values] bool confirmed)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Timeout);
        ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version);
        DateTimeOffset? approvedAt = ticket.ApprovedAtUtc;
        DateTimeOffset expiry = ticket.CreatedAtUtc.AddHours(2);

        ticket.BeginTimeoutChange(
            new TicketOperation { Kind = TicketOperationKind.SetTimeoutExpiry, ExpiryUtc = expiry, RequestedBy = 3 });

        // Act
        if (confirmed)
            ticket.SetDuration(seconds: 7200, moderatorId: 3, expiry);

        ticket.Pending = null;

        // Assert
        ticket.Pending.ShouldBeNull();
        ticket.DurationSeconds.ShouldBe(confirmed ? 7200 : 3600);
        ticket.ApprovedByUserId.ShouldBe(confirmed ? null : 4UL);
        ticket.ApprovedAtUtc.ShouldBe(confirmed ? null : approvedAt);
    }

    [Test]
    public void Approve_AfterEdit_PreservesOriginalApproval([Values] bool anotherReviewer)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version);
        DateTimeOffset? approvedAt = ticket.ApprovedAtUtc;

        DateTimeOffset approvalHistoryTimestamp = ticket.ModificationHistory[0].Timestamp.ShouldNotBeNull();
        ticket.SetComment("Changed", moderatorId: 3);

        int version = ticket.Version;
        TicketActor reviewer = new TicketActor(GuildId: 1, anotherReviewer ? 5UL : 4UL, IsAdministrator: true, CanTimeoutMembers: false);

        // Act
        ticket.Approve(reviewer, ticket.Version);

        // Assert
        ticket.ApprovedByUserId.ShouldBe(4UL);
        ticket.ApprovedAtUtc.ShouldBe(approvedAt);
        ticket.Version.ShouldBe(version);
        ticket.ModificationHistory.Count.ShouldBe(2);
        ticket.ModificationHistory[0].Action.ShouldBe(TicketHistoryAction.Approved);
        ticket.ModificationHistory[0].Timestamp.ShouldBe(approvalHistoryTimestamp);
        ticket.ModificationHistory[1].Action.ShouldBe(TicketHistoryAction.SetComment);
    }

    [Test]
    public void Content_UnapprovedTicketEdited_RemainsUnapproved([Values] bool duration)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);

        // Act
        if (duration)

            ticket.SetDuration(seconds: 60, moderatorId: 3, canReview: true);

        else

            ticket.SetComment("Changed", moderatorId: 3);


        // Assert
        ticket.ApprovedByUserId.ShouldBeNull();
        ticket.ApprovedAtUtc.ShouldBeNull();
    }

    [Test]
    public void Content_UnchangedThenExpired_PreservesApproval()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban);
        ticket.Approve(new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: true, CanTimeoutMembers: false), ticket.Version);

        // Act
        ticket.SetComment("reason", moderatorId: 4);
        ticket.SetDuration(seconds: null, moderatorId: 4);
        ticket.End(TicketStatus.Expired);

        // Assert
        ticket.ApprovedByUserId.ShouldBe(4UL);
    }

    [Test]
    public void Content_AutomaticallyAcceptedTicketEdited_PreservesAcceptance()
    {
        // Arrange
        Ticket ticket = TicketTests.Create(TicketAction.Ban, canReview: true);

        // Act
        ticket.SetComment("Changed", moderatorId: 4);

        // Assert
        ticket.ApprovedAtUtc.ShouldNotBeNull();
    }

    [Test]
    public void CanCorrect_SeniorModerator_CanEditEveryStoredType([Values] TicketAction action)
    {
        // Arrange
        Ticket ticket = TicketTests.Create(action);

        // Act
        bool allowed = ticket.CanCorrect(
            new TicketActor(GuildId: 1, UserId: 4, IsAdministrator: false, CanTimeoutMembers: false, CanViewAuditLog: true));

        // Assert
        allowed.ShouldBeTrue();
    }
}