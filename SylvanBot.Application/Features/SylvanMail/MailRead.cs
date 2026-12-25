namespace SylvanBot.Application.Features.SylvanMail;

public readonly record struct MailRead(bool Mapped, Optional<SylvanMailConversation> Changed)
{
    public static MailRead Apply(Optional<SylvanMailConversation> mapped)
    {
        if (!mapped.TryGet(out SylvanMailConversation? post))
            return default;

        return new MailRead(Mapped: true, post.MarkRead() ? post : default(Optional<SylvanMailConversation>));
    }
}