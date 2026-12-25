using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class MailConfiguration(IDbContextFactory<BotDbContext> contexts)
{
    private volatile SylvanMailSettings? _current;

    public Optional<SylvanMailSettings> Current => _current is { } settings ? settings : default(Optional<SylvanMailSettings>);

    public bool IsDestination(ulong guildId, ulong forumId) =>
        _current is { } settings && settings.GuildId == guildId && settings.ForumId == forumId;

    public async Task LoadAsync(CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        _current = await db.SylvanMailSettings
            .SingleOrDefaultAsync(ct);
    }

    public async Task<SylvanMailSettings> ConfigureAsync(
        ulong guildId,
        Optional<ulong> forumId,
        Optional<ulong> roleId,
        Optional<int> closeAfterHours,
        CancellationToken ct)
    {
        if (closeAfterHours is { HasValue: true, Value: not (6 or 12 or 24 or 36 or 48 or 72) })
            throw new BotCommandException("Choose a closing delay of 6, 12, 24, 36, 48 or 72 hours.");

        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        SylvanMailSettings? saved = await db.SylvanMailSettings
            .SingleOrDefaultAsync(ct);

        if (saved is not null && saved.GuildId != guildId)
            throw new BotCommandException("ModMail already has a different guild destination. No settings changed.");

        if (saved is null && (!forumId.HasValue || !roleId.HasValue))
            throw new BotCommandException("Choose both a private forum and a ping role to enable ModMail.");

        if (saved is null)
        {
            saved = new SylvanMailSettings { GuildId = guildId };
            db.SylvanMailSettings.Add(saved);
        }

        saved.ForumId = forumId.Or(saved.ForumId);
        saved.RoleId = roleId.Or(saved.RoleId);
        saved.CloseAfterHours = closeAfterHours.Or(saved.CloseAfterHours);

        await db.SaveChangesAsync(ct);
        return _current = saved;
    }
}