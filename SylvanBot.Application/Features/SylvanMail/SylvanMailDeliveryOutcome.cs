namespace SylvanBot.Application.Features.SylvanMail;

public sealed record SylvanMailDeliveryOutcome(SylvanMailDeliveryState State, string MemberDetail, Optional<string> Response = default)
{
    public static readonly SylvanMailDeliveryOutcome Complete = new SylvanMailDeliveryOutcome(SylvanMailDeliveryState.Delivered, string.Empty);

    public string StaffDetail => Response.TryGet(out string? response) ? $"{MemberDetail}\n{response}" : MemberDetail;

    public static SylvanMailDeliveryOutcome FromFailure(int confirmedParts, Exception error, Optional<string> response = default)
    {
        string count = confirmedParts == 1 ? "1 confirmed part" : $"{confirmedParts} confirmed parts";

        if (error is SylvanMailUnconfirmedException)
            return new SylvanMailDeliveryOutcome(
                SylvanMailDeliveryState.Uncertain,
                $"Uncertain delivery ({count}). No automatic resend. Check what arrived before sending again.",
                response);

        string reason = error is BotCommandException ? error.Message : "No automatic resend.";

        return confirmedParts == 0
            ? new SylvanMailDeliveryOutcome(SylvanMailDeliveryState.Unpublished, $"Nothing was delivered. {reason}", response)
            : new SylvanMailDeliveryOutcome(
                SylvanMailDeliveryState.Partial,
                $"Partial delivery ({count}). {reason} Check what arrived before sending again.",
                response);
    }
}