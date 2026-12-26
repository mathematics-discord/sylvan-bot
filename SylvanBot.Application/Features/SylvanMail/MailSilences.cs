using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;
using static SylvanBot.Application.Features.SylvanMail.MailCases;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class MailSilences(IDbContextFactory<BotDbContext> contexts)
{
    public const int ReasonLimit = 1850;

    public const string RestoredMessage =
        "Your ModMail access has been re-instated. Messages you send will now be delivered to the Moderation Team as usual.";

    public static string SilenceMessage(DateTimeOffset expiresAt, Optional<string> reason)
    {
        string text = $"You have been temporarily prevented from sending messages to ModMail. This will expire <t:{expiresAt.ToUnixTimeSeconds()
        }:R>.";

        return reason.TryGet(out string? body) && !string.IsNullOrWhiteSpace(body)
            ? $"{text}\n\nThe reason for this is as follows:\n\n{body.Trim()}"
            : text;
    }

    public static (SylvanMailSilence Silence, Optional<SylvanMailConversation> Reopened) Change(
        SylvanMailConversation post,
        Optional<SylvanMailSilence> open,
        Optional<string> duration,
        DateTimeOffset now)
    {
        if (open.TryGet(out SylvanMailSilence? current) && current.StartedAt <= now && now < current.ExpiresAt)
        {
            if (!duration.TryGet(out string? replacement))
            {
                current.End(now);

                if (post.Status != SylvanMailStatus.Resolved)
                    return (current, default);

                post.Unresolve();
                return (current, post);
            }

            current.ExpiresAt = SylvanMailSilence.ParseExpiry(replacement, now);
            return (current, default);
        }

        if (!duration.TryGet(out string? value))
            throw new BotCommandException($"<@{post.UserId}> can already send messages to ModMail.");

        DateTimeOffset expiry = SylvanMailSilence.ParseExpiry(value, now);
        current?.End(now);

        SylvanMailSilence silence = new SylvanMailSilence
        {
            GuildId = post.GuildId, UserId = post.UserId, StartedAt = now, ExpiresAt = expiry,
        };

        return (silence, default);
    }

    public async Task<Optional<string>> RefusalAsync(ulong guildId, ulong userId, DateTimeOffset sentAt, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        SylvanMailSilence? silence = await db.SylvanMailSilences
            .FirstOrDefaultAsync(SylvanMailSilence.Covering(guildId, userId, sentAt), ct);

        return silence is null ? default(Optional<string>) : silence.Refusal();
    }

    public async Task<(SylvanMailSilence Silence, Optional<SylvanMailConversation> Reopened)> ChangeAsync(
        ulong threadId,
        Optional<string> duration,
        CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        if (await (from post in CurrentPosts(db)
                    where post.ThreadId == threadId
                    from silence in db.SylvanMailSilences
                        .Where(item => item.GuildId == post.GuildId && item.UserId == post.UserId && item.EndedAt == null)
                        .DefaultIfEmpty()
                    select new { Post = post, Silence = silence })
                .SingleOrDefaultAsync(ct) is not { } current)
            throw new BotCommandException(Unmapped);

        (SylvanMailSilence Silence, Optional<SylvanMailConversation> Reopened) change =
            Change(current.Post, current.Silence, duration, DateTimeOffset.UtcNow);

        if (change.Silence != current.Silence)
            db.Add(change.Silence);

        await db.SaveChangesAsync(ct);
        return change;
    }
}