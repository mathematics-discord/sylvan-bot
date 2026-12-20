namespace SylvanBot.Application.Features.SylvanMail;

public interface ISylvanMailDiscord
{
    void RequireReady(SylvanMailDestinationKind destination);

    Task<string> InboundPrefixAsync(ulong guildId, SylvanMailMessage message, CancellationToken ct);

    Task PingAfterGapAsync(
        ulong guildId,
        ulong roleId,
        ulong threadId,
        SylvanMailMessage message,
        IReadOnlyList<SylvanMailSilence> silences,
        CancellationToken ct);

    Task<ulong> OpenDmAsync(ulong userId, CancellationToken ct);

    Task<ulong> SendTextAsync(SylvanMailDestination destination, string text, CancellationToken ct);

    Task SendTicketListAsync(ulong guildId, ulong threadId, ulong userId, CancellationToken ct);

    Task<ulong> SendAttachmentAsync(
        SylvanMailDestination destination,
        SylvanMailAttachment attachment,
        byte[] bytes,
        string label,
        CancellationToken ct);

    Task<byte[]> DownloadAsync(SylvanMailAttachment attachment, CancellationToken ct);

    Task<Optional<ulong>> ReportAsync(
        SylvanMailMessage source,
        Optional<ulong> threadId,
        Optional<ulong> receiptId,
        string detail,
        CancellationToken ct);

    Task<Optional<ulong>> AcknowledgeAsync(SylvanMailMessage source, bool first, CancellationToken ct);
}