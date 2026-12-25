namespace SylvanBot.Application.Features.SylvanMail;

// Only thrown once a Discord write has been attempted without a definite response.
public sealed class SylvanMailUnconfirmedException(Exception innerException)
    : Exception("Discord did not confirm the request.", innerException);