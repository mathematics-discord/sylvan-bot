using SylvanBot.Application.Features.Crabs;
using SylvanBot.Features.Crabs;

namespace SylvanBot.Tests.Features.Crabs;

/// <summary>Replays publisher checkpoints without an authenticated Discord client.</summary>
public sealed class CrabProclamationTests
{
    /// <summary>Neither restarting nor a signal for a previous destination can authorise the first send.</summary>
    [Test]
    public void OnlyAnExplicitReleaseForTheGameplayChannelCanStartAnAttempt()
    {
        Proclamation pending = Restart(Proclamation.Pending);
        pending.Release(0, 0).ShouldBe(pending);
        pending.Release(100, 200).ShouldBe(pending);
        Should.Throw<InvalidOperationException>(() => pending.Begin(42, 7));

        Proclamation released = Restart(pending.Release(200, 200));
        released.State.ShouldBe(Proclamation.Stage.Released);
        released.Release(200, 200).ShouldBe(released);
        released.Release(300, 300).ShouldBe(released);
        released.Begin(42, 7).Channel.ShouldBe(200UL);
    }

    /// <summary>After a lost send acknowledgement a readback may complete the receipt, never send again.</summary>
    [Test]
    public void RecoveryKeepsTheOriginalMarkerAndCannotReopenADeletedMessage()
    {
        Proclamation attempt = Restart(Proclamation.Pending.Release(99, 99).Begin(500, 801));
        attempt.Marker.ShouldBe(801);
        attempt.Channel.ShouldBe(99UL);
        attempt.Release(99, 99).ShouldBe(attempt);
        Should.Throw<InvalidOperationException>(() => attempt.Begin(600, 802));
        Should.Throw<InvalidOperationException>(() => attempt.Confirm(500));

        Proclamation confirmed = Restart(attempt.Confirm(501));
        confirmed.Message.ShouldBe(501UL);
        confirmed.Release(99, 99).ShouldBe(confirmed);
        Should.Throw<InvalidOperationException>(() => confirmed.Begin(600, 802));
        Should.Throw<InvalidOperationException>(() => confirmed.Confirm(605));
    }

    /// <summary>Both deployment selectors must permit production, including in a restored database.</summary>
    [Test]
    public void AConflictingEnvironmentFailsClosed()
    {
        OrderSignal.IsProduction(null, null).ShouldBeFalse();
        OrderSignal.IsProduction("Staging", "Production").ShouldBeFalse();
        OrderSignal.IsProduction("Production", "Staging").ShouldBeFalse();
        OrderSignal.IsProduction("Production", "Development").ShouldBeFalse();
        OrderSignal.IsProduction("Production", null).ShouldBeTrue();
        OrderSignal.IsProduction("Production", "Production").ShouldBeTrue();
    }

    private static Proclamation Restart(Proclamation saved) => Proclamation.Read(saved.Write());
}
