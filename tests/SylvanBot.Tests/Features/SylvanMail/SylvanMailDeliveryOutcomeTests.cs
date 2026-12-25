using SylvanBot.Application.Features.SylvanMail;

namespace SylvanBot.Tests.Features.SylvanMail;

public sealed class SylvanMailDeliveryOutcomeTests
{
    [Test]
    public void FromFailure_UnconfirmedSendAfterAcceptedParts_RemainsUncertain()
    {
        SylvanMailUnconfirmedException timeout = new SylvanMailUnconfirmedException(new TimeoutException());
        SylvanMailDeliveryOutcome outcome = SylvanMailDeliveryOutcome.FromFailure(2, timeout);

        outcome.State.ShouldBe(SylvanMailDeliveryState.Uncertain);
        outcome.MemberDetail.ShouldContain("2 confirmed parts");
    }

    [Test]
    public void FromFailure_DefiniteRefusalAfterAcceptedParts_IsPartial()
    {
        SylvanMailDeliveryOutcome outcome = SylvanMailDeliveryOutcome.FromFailure(1, new BotCommandException("Discord refused this part."));

        outcome.State.ShouldBe(SylvanMailDeliveryState.Partial);
        outcome.MemberDetail.ShouldContain("Discord refused this part.");
    }

    [Test]
    public void FromFailure_BeforeAnySend_IsUnpublished()
    {
        SylvanMailDeliveryOutcome outcome = SylvanMailDeliveryOutcome.FromFailure(0, new TimeoutException());

        outcome.State.ShouldBe(SylvanMailDeliveryState.Unpublished);
    }
}