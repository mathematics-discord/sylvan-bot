using SylvanBot.Gateway;

namespace SylvanBot.Tests.Gateway;

public sealed class DiscordDiagnosticTests
{
    [Test]
    public void RateLimitWarningsNeverForwardWebhookTokens()
    {
        const string token = "synthetic-token";
        DiscordBotHostedService.DiagnosticKind("Rate limit /webhooks/123/" + token).ShouldBe("rate limit");
        DiscordBotHostedService.DiagnosticKind("interaction failed " + token).ShouldBe("client event");
    }
}
