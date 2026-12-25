namespace SylvanBot.Application.Features.SylvanMail;

public interface ISylvanMailDiscord
{
    Task<string> InboundPrefixAsync(ulong guildId, SylvanMailMessage message, CancellationToken ct);

    Task<ulong> OpenDmAsync(ulong userId, CancellationToken ct);

    Task SendTextAsync(SylvanMailDestination destination, string text, CancellationToken ct);

    Task SendTicketListAsync(ulong guildId, ulong threadId, ulong userId, CancellationToken ct);

    Task SendAttachmentAsync(
        SylvanMailDestination destination,
        SylvanMailAttachment attachment,
        byte[] bytes,
        string label,
        CancellationToken ct);

    Task<byte[]> DownloadAsync(SylvanMailAttachment attachment, CancellationToken ct);

    Optional<string> ResponseDetails(Exception error);

    Task ReportAsync(ulong threadId, ulong sourceId, string detail, bool reply, CancellationToken ct);
}