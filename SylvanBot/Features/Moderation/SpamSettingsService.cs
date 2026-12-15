using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Moderation;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.Moderation;

using DotNext;

public sealed class SpamSettingsService(IDbContextFactory<BotDbContext> contexts)
{
    private readonly ConcurrentDictionary<ulong, SpamDetectorOptions> _settings =
        new ConcurrentDictionary<ulong, SpamDetectorOptions>();

    public Optional<SpamDetectorOptions> Current(ulong guildId) =>
        _settings.TryGetValue(key: guildId, out SpamDetectorOptions? settings)
            ? new Optional<SpamDetectorOptions>(settings)
            : default;

    public async Task<Optional<SpamDetectorOptions>> GetCurrentAsync(ulong guildId, CancellationToken ct)
    {
        await using BotDbContext dbContext = await contexts.CreateDbContextAsync(ct);

        ImageSpamSettings? settings = await dbContext.ImageSpamSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.GuildId == guildId, cancellationToken: ct);

        if (settings is not { IsEnabled: true })
        {
            _settings.TryRemove(key: guildId, value: out _);

            return default;
        }

        SpamDetectorOptions options = ToOptions(settings);
        _settings[guildId] = options;

        return new Optional<SpamDetectorOptions>(options);
    }

    public async Task LoadEnabledSettingsAsync(CancellationToken ct)
    {
        await using BotDbContext dbContext = await contexts.CreateDbContextAsync(ct);

        List<ImageSpamSettings> settings = await dbContext.ImageSpamSettings
            .AsNoTracking()
            .Where(x => x.IsEnabled)
            .ToListAsync(ct);

        foreach (ImageSpamSettings setting in settings)
            _settings[setting.GuildId] = ToOptions(setting);
    }

    public async Task<SpamDetectorOptions> UpsertAsync(
        ulong guildId,
        int? requiredChannelCount,
        int? requiredAttachmentCount,
        int? burstDurationSeconds,
        int? editedMessageCount,
        int? editWindowSeconds,
        CancellationToken ct)
    {
        await using BotDbContext dbContext = await contexts.CreateDbContextAsync(ct);

        ImageSpamSettings? settings = await dbContext.ImageSpamSettings
            .SingleOrDefaultAsync(x => x.GuildId == guildId, cancellationToken: ct);

        if (settings is null)
        {
            settings = ImageSpamSettings.CreateDefault(guildId);
            dbContext.ImageSpamSettings.Add(settings);
        }

        settings.Update(
            requiredChannelCount: requiredChannelCount,
            requiredAttachmentCount: requiredAttachmentCount,
            burstDurationSeconds: burstDurationSeconds,
            editedMessageCount: editedMessageCount,
            editWindowSeconds: editWindowSeconds);

        await dbContext.SaveChangesAsync(ct);

        SpamDetectorOptions options = ToOptions(settings);
        _settings[guildId] = options;

        return options;
    }

    private static SpamDetectorOptions ToOptions(ImageSpamSettings settings) =>
        new SpamDetectorOptions
        {
            Window = settings.BurstDurationSeconds,
            EditedMessageCount = settings.EditedMessageCount,
            EditWindowSeconds = settings.EditWindowSeconds,
            DistinctChannelThreshold = settings.RequiredChannelCount,
            RequiredAttachmentCount = settings.RequiredAttachmentCount,
        };
}