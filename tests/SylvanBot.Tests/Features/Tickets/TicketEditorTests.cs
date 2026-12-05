using SylvanBot.Features.Tickets;

namespace SylvanBot.Tests.Features.Tickets;

public sealed class TicketEditorTests
{
    [Test]
    public async Task ExpiredEditorCannotSubmitOrReleaseItsReplacement()
    {
        Clock clock = new Clock();
        TicketEditors editors = new TicketEditors(clock);
        await editors.OpenAsync(1, 10, 2, 100, () => Task.CompletedTask);
        await Should.ThrowAsync<BotCommandException>(() => editors.OpenAsync(1, 10, 3, 101, () => Task.CompletedTask));

        clock.Now = clock.Now.AddMinutes(16);
        await editors.OpenAsync(1, 10, 2, 102, () => Task.CompletedTask);
        await Should.ThrowAsync<BotCommandException>(() => editors.SubmitAsync(1, 10, 2, 100, () => Task.CompletedTask));
        await Should.ThrowAsync<BotCommandException>(() => editors.SubmitAsync(1, 10, 3, 102, () => Task.CompletedTask));
        await Should.ThrowAsync<BotCommandException>(() => editors.OpenAsync(1, 10, 3, 103, () => Task.CompletedTask));
        await editors.SubmitAsync(1, 10, 2, 102, () => Task.CompletedTask);
        await editors.OpenAsync(1, 10, 3, 104, () => Task.CompletedTask);
    }

    [Test]
    public async Task OwnerCanReclaimTheirEditorButOthersCannot()
    {
        Clock clock = new Clock();
        TicketEditors editors = new TicketEditors(clock);
        await editors.OpenAsync(1, 10, 2, 100, () => Task.CompletedTask);
        await editors.OpenAsync(1, 10, 2, 101, () => Task.CompletedTask);

        BotCommandException refusal = await Should.ThrowAsync<BotCommandException>(
            () => editors.OpenAsync(1, 10, 3, 102, () => Task.CompletedTask));
        refusal.Message.ShouldContain("<@2>");
        refusal.Message.ShouldContain($"<t:{clock.Now.AddMinutes(15).ToUnixTimeSeconds()}:R>");

        await Should.ThrowAsync<BotCommandException>(() => editors.SubmitAsync(1, 10, 2, 100, () => Task.CompletedTask));
        await editors.SubmitAsync(1, 10, 2, 101, () => Task.CompletedTask);
        await editors.OpenAsync(1, 10, 3, 103, () => Task.CompletedTask);
    }

    [Test]
    public async Task FailedInteractionReleasesTheEditor()
    {
        TicketEditors editors = new TicketEditors(TimeProvider.System);
        static Task Fail() => throw new InvalidOperationException();
        await Should.ThrowAsync<InvalidOperationException>(() => editors.OpenAsync(1, 10, 2, 100, Fail));
        await editors.OpenAsync(1, 10, 3, 101, () => Task.CompletedTask);
        await Should.ThrowAsync<InvalidOperationException>(() => editors.SubmitAsync(1, 10, 3, 101, Fail));
        await editors.OpenAsync(1, 10, 2, 102, () => Task.CompletedTask);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}