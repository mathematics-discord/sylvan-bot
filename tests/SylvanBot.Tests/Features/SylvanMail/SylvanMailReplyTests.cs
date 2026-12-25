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
        Optional<string> draft = SylvanMailReply.Parse(content: text, botId: 42, replyToBot: reply, replyPingEnabled: ping);

        // Assert
        draft.Value.ShouldBe("hello");
    }

    [Test]
    public void Parse_PingedReplyToSylvan_PreparesDraft()
    {
        // Act
        Optional<string> draft = SylvanMailReply.Parse("hello <@99>", botId: 42, replyToBot: true, replyPingEnabled: true);

        // Assert
        draft.Value.ShouldBe("hello <@99>");
    }

    [TestCase(arg1: false, arg2: false)]
    [TestCase(arg1: false, arg2: true)]
    [TestCase(arg1: true, arg2: false)]
    public void Parse_MissingReplyTrigger_LeavesDiscussionUnsent(bool reply, bool ping)
    {
        // Act
        Optional<string> draft = SylvanMailReply.Parse("hello <@99>", botId: 42, replyToBot: reply, replyPingEnabled: ping);

        // Assert
        draft.HasValue.ShouldBeFalse();
    }

    [Test]
    public void Parse_OrdinaryDiscussion_LeavesNoDraft()
    {
        SylvanMailReply.Parse("What do you think?", 42, replyToBot: false, replyPingEnabled: false).HasValue.ShouldBeFalse();
    }

    [Test]
    public void Parse_RemovedAndRestoredMention_UsesCurrentText()
    {
        SylvanMailReply.Parse("<@42> original", 42, false, false).HasValue.ShouldBeTrue();
        SylvanMailReply.Parse("edited", 42, false, false).HasValue.ShouldBeFalse();
        Optional<string> restored = SylvanMailReply.Parse("<@!42> edited <@99> <@42>", 42, false, false);
        restored.Value.ShouldBe("edited <@99>");
    }

    [Test]
    public void Validation_MentionOnly_NeedsAnAttachment()
    {
        string body = SylvanMailReply.Parse("<@42>", 42, false, false).Value;
        body.ShouldBeEmpty();
        SylvanMailContent message = Message(body);

        message.ValidationError().Value.ShouldContain("no supported text");
        (message with { Attachments = ImmutableArray.Create(File) }).ValidationError().HasValue.ShouldBeFalse();
    }

    [Test]
    public void Validation_UnsupportedContent_RejectsEvenWithText()
    {
        (Message("hello") with { UnsupportedContent = true }).ValidationError().Value.ShouldContain("unsupported");
    }

    [TestCase(16000, 10, 1, false)]
    [TestCase(16001, 0, 0, true)]
    [TestCase(1, 11, 1, true)]
    [TestCase(1, 1, -1, true)]
    [TestCase(1, 1, 8388609, true)]
    [TestCase(1, 3, 8388608, false)]
    [TestCase(1, 4, 8388608, true)]
    public void Validation_EnforcesPayloadLimits(int length, int count, int bytes, bool rejected)
    {
        SylvanMailContent message = Message(new string('a', length)) with
        {
            Attachments = Enumerable.Repeat(File with { Size = bytes }, count)
                .ToImmutableArray(),
        };

        message.ValidationError().HasValue.ShouldBe(rejected);
    }

    private static SylvanMailContent Message(string content) =>
        new SylvanMailContent(content, [], false);
}