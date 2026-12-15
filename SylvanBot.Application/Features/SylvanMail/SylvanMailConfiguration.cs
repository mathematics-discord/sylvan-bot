using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailConfiguration(IDbContextFactory<BotDbContext> contexts, ISylvanMailForum forum, SylvanMailLocks locks)
{
    private volatile SylvanMailSettings? _current;

    public event EventHandler? DestinationChanged;

    public SylvanMailSettings? Current => _current;

    public bool IsDestination(ulong guildId, ulong forumId) =>
        _current is { } settings && settings.GuildId == guildId && settings.ForumId == forumId;

    public async Task LoadAsync(CancellationToken ct)
    {
        using IDisposable settingsLock = await locks.SettingsAsync(ct);
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        _current = await db.SylvanMailSettings.SingleOrDefaultAsync(ct);
    }

    public async Task<bool> PrepareTagsAsync(SylvanMailSettings settings, CancellationToken ct) =>
        IsDestination(settings.GuildId, settings.ForumId) && await forum.EnsureStatusTagsAsync(settings.GuildId, settings.ForumId, ct);

    public async Task<(SylvanMailSettings Settings, bool TagsReady)> ConfigureAsync(
        ulong guildId, Optional<ulong> forumId, Optional<ulong> roleId, Optional<int> closeAfterHours, CancellationToken ct)
    {
        if (closeAfterHours is { HasValue: true, Value: not (6 or 12 or 24 or 36 or 48 or 72) })
            throw new BotCommandException("Choose a closing delay of 6, 12, 24, 36, 48 or 72 hours.");

        using IDisposable settingsLock = await locks.SettingsAsync(ct);
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
        SylvanMailSettings? saved = await db.SylvanMailSettings.SingleOrDefaultAsync(ct);

        if (saved is not null && saved.GuildId != guildId)
            throw new BotCommandException("ModMail already has a different guild destination. No settings changed.");

        if (saved is null && (!forumId.HasValue || !roleId.HasValue))
            throw new BotCommandException("Choose both a private forum and a ping role to enable ModMail.");

        if (forumId is { HasValue: true, Value: var selectedForum })
            await forum.ValidateForumAsync(guildId, selectedForum, ct);

        var destinationChanged = saved is null || (forumId.HasValue && forumId.Value != saved.ForumId);
        if (saved is null)
        {
            saved = new SylvanMailSettings { GuildId = guildId };
            db.SylvanMailSettings.Add(saved);
        }

        if (forumId.HasValue)
            saved.ForumId = forumId.Value;

        if (roleId.HasValue)
            saved.RoleId = roleId.Value;

        if (closeAfterHours.HasValue)
            saved.CloseAfterHours = closeAfterHours.Value;

        await db.SaveChangesAsync(ct);
        _current = saved;

        if (destinationChanged)
            DestinationChanged?.Invoke(this, EventArgs.Empty);

        var tagsReady = await forum.EnsureStatusTagsAsync(guildId, saved.ForumId, ct);
        return (saved, tagsReady);
    }
}