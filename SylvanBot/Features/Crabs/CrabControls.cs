using System.Text.Json;
using StackExchange.Redis;
using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

public sealed class CrabControls(IServiceProvider services, IHostEnvironment environment, TimeProvider clock, ILogger logger)
{
    public const string Eaten = "The Admiralty regrets to inform you that this expedition’s manifest has been eaten.";
    public const string Unavailable = "The Admiralty’s temporary records are unavailable. Please try again later.";
    private const string Expired = "That control has expired or has already been used.";
    private const string Forbidden = "That control is not available to you here.";

    // Resolve Valkey only after acknowledgement. A connection failure must not prevent a roll.
    private IDatabase Cache => services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

    public async Task<string> OfferAsync(CrabOffer offer)
    {
        var token = await StoreAsync(offer.GuildId, "offer", offer, offer.ExpiresUtc);
        return $"cr3:name:{token}";
    }

    public async Task<CrabOffer> ReadOfferAsync(string token, ulong guild, ulong channel, ulong user, bool claim)
    {
        RedisKey key = Key(guild, "offer", token);
        RedisValue value = await Cache.StringGetAsync(key);
        CrabOffer offer = Read<CrabOffer>(value, Expired);

        DateTimeOffset now = clock.GetUtcNow();
        if (now >= offer.ExpiresUtc)
            throw new BotCommandException(Expired);

        if (!offer.Allows(guild, channel, user, now))
            throw new BotCommandException(Forbidden);

        // Each token is immutable. Only the authenticated submitter can consume it.
        if (claim && await Cache.StringGetDeleteAsync(key) != value)
            throw new BotCommandException(Expired);

        return offer;
    }

    public async Task<string> ManifestAsync(CrabManifest manifest)
    {
        var token = await StoreAsync(manifest.GuildId, "manifest", manifest, manifest.ExpiresUtc);
        return $"cr3:open:{token}";
    }

    public async Task<CrabManifest> ReadManifestAsync(string token, ulong guild, ulong channel)
    {
        RedisValue value = await Cache.StringGetAsync(Key(guild, "manifest", token));
        CrabManifest manifest = Read<CrabManifest>(value, Eaten);
        if (manifest.ExpiresUtc <= clock.GetUtcNow())
            throw new BotCommandException(Eaten);

        if (manifest.GuildId != guild || manifest.ChannelId != channel || manifest.Rows.Length is < 2 or > Navy.Size)
            throw new BotCommandException(Forbidden);

        return manifest;
    }

    public Task<string> ViewAsync(View view) => StoreAsync(view.GuildId, view.Kind, view, view.ExpiresUtc);

    public async Task<View> ReadViewAsync(string kind, string token, ulong guild, ulong channel, ulong user, int page)
    {
        if (kind is not ("history" or "manifest-page"))
            throw new BotCommandException(Forbidden);

        RedisValue value = await Cache.StringGetAsync(Key(guild, kind, token));
        var expired = string.Equals(kind, "history", StringComparison.Ordinal) ? Expired : Eaten;
        View view = Read<View>(value, expired);
        if (view.ExpiresUtc <= clock.GetUtcNow())
            throw new BotCommandException(expired);

        if (!view.Allows(kind, guild, channel, user, page))
            throw new BotCommandException(Forbidden);

        return view;
    }

    private T Read<T>(RedisValue value, string expired) where T : class
    {
        if (value.IsNull)
        {
            logger.Information("Crab {Control} expired or already consumed", typeof(T).Name);
            throw new BotCommandException(expired);
        }

        return JsonSerializer.Deserialize<T>((string)value!) ?? throw new BotCommandException(Unavailable);
    }

    private RedisKey Key(ulong guild, string kind, string token)
    {
        if (!Guid.TryParseExact(token, "N", out _))
            throw new BotCommandException(Forbidden);

        // The random token is the opaque reference to this call or its viewer-specific page session.
        return $"{environment.EnvironmentName}:{guild}:crabs:v3:{token}:{kind}";
    }

    private async Task<string> StoreAsync<T>(ulong guild, string kind, T data, DateTimeOffset deadline)
    {
        if (deadline <= clock.GetUtcNow())
            throw new BotCommandException(Expired);

        var token = Guid.NewGuid().ToString("N");
        var saved = await Cache.StringSetAsync(Key(guild, kind, token), JsonSerializer.Serialize(data), deadline.UtcDateTime, ValueCondition.NotExists);
        return saved ? token : throw new BotCommandException(Unavailable);
    }

    public sealed record View(ulong GuildId, ulong ChannelId, ulong Viewer, DateTimeOffset ExpiresUtc, long Count, string? Manifest)
    {
        public string Kind => Manifest is null ? "history" : "manifest-page";
        public int Pages => checked((int)((Count + 19) / 20));

        public int Turn(int page, string action) => action switch
        {
            "first" when page > 0 => 0,
            "prev" when page > 0 => page - 1,
            "next" when page < Pages - 1 => page + 1,
            "last" when page < Pages - 1 => Pages - 1,
            _ => throw new BotCommandException(Forbidden),
        };

        public bool Allows(string kind, ulong guild, ulong channel, ulong user, int page) =>
            string.Equals(kind, Kind, StringComparison.Ordinal) && GuildId == guild && ChannelId == channel && Viewer == user
            && page >= 0 && page < Pages;
    }
}
