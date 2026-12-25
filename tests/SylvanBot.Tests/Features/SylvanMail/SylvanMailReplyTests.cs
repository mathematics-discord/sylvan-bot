using System.Collections.Immutable;
using SylvanBot.Application.Features.SylvanMail;

namespace SylvanBot.Tests.Features.SylvanMail;

[TestFixture]
public sealed class SylvanMailReplyTests
{
    private static readonly SylvanMailAttachment File = new SylvanMailAttachment("url", "file.txt", 1, false);

    [TestCase("<@42> hello", arg2: false, arg3: false)]
    [TestCase("<@!42> hello", arg2: false, arg3: false)]
    [TestCase("<@42> hello", arg2: true, arg3: true)]
    [TestCase("<@!42> hello", arg2: true, arg3: false)]
    public void Parse_ExplicitBodyMention_PreparesDraft(string text, bool reply, bool ping)
    {
        // Act
        SylvanMailReply? draft = SylvanMailReply.Parse(content: text, botId: 42, replyToBot: reply, replyPingEnabled: ping);

        // Assert
        draft.ShouldNotBeNull();
        draft.Content.ShouldBe("hello");
    }

    [Test]
    public void Parse_PingedReplyToSylvan_PreparesDraft()
    {
        // Act
        SylvanMailReply? draft = SylvanMailReply.Parse("hello <@99>", botId: 42, replyToBot: true, replyPingEnabled: true);

        // Assert
        draft.ShouldNotBeNull();
        draft.Content.ShouldBe("hello <@99>");
    }

    [TestCase(arg1: false, arg2: false)]
    [TestCase(arg1: false, arg2: true)]
    [TestCase(arg1: true, arg2: false)]
    public void Parse_MissingReplyTrigger_LeavesDiscussionUnsent(bool reply, bool ping)
    {
        // Act
        SylvanMailReply? draft = SylvanMailReply.Parse("hello <@99>", botId: 42, replyToBot: reply, replyPingEnabled: ping);

        // Assert
        draft.ShouldBeNull();
    }

    [Test]
    public void Parse_OrdinaryDiscussion_LeavesNoDraft()
    {
        SylvanMailReply.Parse("What do you think?", 42, replyToBot: false, replyPingEnabled: false).ShouldBeNull();
    }

    [Test]
    public void Parse_RemovedAndRestoredMention_UsesCurrentText()
    {
        SylvanMailReply.Parse("<@42> original", 42, false, false).ShouldNotBeNull();
        SylvanMailReply.Parse("edited", 42, false, false).ShouldBeNull();
        SylvanMailReply? restored = SylvanMailReply.Parse("<@!42> edited <@99> <@42>", 42, false, false);
        restored.ShouldNotBeNull().Content.ShouldBe("edited <@99>");
    }

    [Test]
    public void Validation_MentionOnly_NeedsAnAttachment()
    {
        SylvanMailReply reply = SylvanMailReply.Parse("<@42>", 42, false, false).ShouldNotBeNull();
        SylvanMailMessage message = Message(reply.Content);

        SylvanMailContent.ValidationError(message).Value.ShouldContain("no supported text");
        SylvanMailContent.ValidationError(message with { Attachments = ImmutableArray.Create(File) }).HasValue.ShouldBeFalse();
    }

    [Test]
    public void Validation_UnsupportedContent_RejectsEvenWithText()
    {
        SylvanMailContent.ValidationError(Message("hello") with { UnsupportedContent = true }).Value.ShouldContain("unsupported");
    }

    [TestCase(16000, 10, 1, false)]
    [TestCase(16001, 0, 0, true)]
    [TestCase(1, 11, 1, true)]
    [TestCase(1, 1, 8388609, true)]
    [TestCase(1, 3, 8388608, false)]
    [TestCase(1, 4, 8388608, true)]
    public void Validation_EnforcesPayloadLimits(int length, int count, int bytes, bool rejected)
    {
        SylvanMailMessage message = Message(new string('a', length)) with
        {
            Attachments = ImmutableArray.Create(Enumerable.Repeat(File with { Size = bytes }, count) as SylvanMailAttachment[]),
        };

        SylvanMailContent.ValidationError(message).HasValue.ShouldBe(rejected);
    }

    private static SylvanMailMessage Message(string content) =>
        new SylvanMailMessage(1, 2, 3, DateTimeOffset.UnixEpoch, "staff", content, [], false);
}