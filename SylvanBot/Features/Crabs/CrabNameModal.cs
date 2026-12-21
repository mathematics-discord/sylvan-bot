namespace SylvanBot.Features.Crabs;

/// <summary>Discord form for a single inspection naming offer.</summary>
public sealed class CrabNameModal : IModal
{
    /// <summary>Grammar and moderation warning shown before submission.</summary>
    public const string Warning = "AutoMod applies. If the crab’s name triggers a timeout or ban rule, we’ll reject it and apply the same penalty "
        + "as if you’d posted it in a Discord message. You can be timed out or banned from this server. Bans can be permanent.\n"
        + "Fuck about and find out.\nUse 1–32 characters. A–Z and a–z only, with a single space or hyphen between words.";

    /// <summary>Default title of the naming form.</summary>
    public string Title => "Commission a name";

    /// <summary>Original untrimmed submission. Never include it in a failure log or moderation reason.</summary>
    [InputLabel("Name")]
    [ModalTextInput("name", TextInputStyle.Short, minLength: 1, maxLength: 32)]
    public string Name { get; set; } = string.Empty;

    // The prefix is recognised by TicketAuditReader. Never pass the matcher’s excerpt to Discord.
    internal static string AuditReason(long ruleId, ulong interactionId) =>
        $"Automatic action: message matches pattern {ruleId}\nCrab naming interaction {interactionId}";

    internal static Modal Build(int number, string token) => new ModalBuilder()
        .WithTitle($"Commission a name · {CrabPresentation.Number(number)}")
        .WithCustomId($"cr3:submit:{token}")
        .AddTextDisplay(Warning)
        .AddLabel(
            "Name",
            new TextInputBuilder()
                .WithCustomId("name")
                .WithStyle(TextInputStyle.Short)
                .WithMinLength(1)
                .WithMaxLength(32)
                .WithRequired(true))
        .Build();
}
