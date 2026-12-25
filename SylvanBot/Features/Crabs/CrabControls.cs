using System.Text.Json;
using StackExchange.Redis;
using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

/// <summary>Stores expiring Valkey controls for inspections, manifests, and private pages.</summary>
/// <param name="services">Resolves Valkey on demand so connection failures cannot prevent the draw.</param>
/// <param name="environment">Separates control keys by runtime environment.</param>
/// <param name="clock">Checks original control deadlines.</param>
/// <param name="logger">Records control failures without logging tokens or submissions.</param>
public sealed class CrabControls(IServiceProvider services, IHostEnvironment environment, TimeProvider clock, ILogger logger)
{
    /// <summary>Private reply when a manifest or its page session has expired.</summary>
    public const string Eaten = "The Admiralty regrets to inform you that this expedition’s manifest has been eaten.";

    /// <summary>Private fallback when temporary storage cannot be reached.</summary>
    public const string Unavailable = "The Admiralty’s temporary records are unavailable. Please try again later.";

    private const string Expired = "That control has expired or has already been used.";
    private const string Forbidden = "That control is not available to you here.";

    // Resolve Valkey only after acknowledgement. A connection failure must not prevent a roll.
    private IDatabase Cache => services
        .GetRequiredService<IConnectionMultiplexer>()
        .GetDatabase();

    /// <summary>Creates an opaque button at the offer’s original expiry.</summary>
    /// <param name="offer">Authority for one inspected officer.</param>
    /// <returns>Custom ID of the naming button.</returns>
    public async Task<string> OfferAsync(CrabOffer offer)
    {
        string token = await StoreAsync(offer.GuildId, "offer", offer, offer.ExpiresUtc);
        return $"cr3:name:{token}";
    }

    /// <summary>Authenticates the offer before an optional atomic consume. A failed or uncertain claim authorises no decision.</summary>
    /// <param name="token">Opaque offer reference.</param>
    /// <param name="guild">Invoking guild.</param>
    /// <param name="channel">Original gameplay channel.</param>
    /// <param name="user">Authenticated caller.</param>
    /// <param name="claim">False to open a modal, true to consume on submission.</param>
    /// <returns>The authorised, unexpired offer. A claim returns only after the stored value is removed and verified.</returns>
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

    /// <summary>Stores the dispatch manifest until its fixed expiry.</summary>
    /// <param name="manifest">Frozen crew without display names.</param>
    /// <returns>Custom ID for opening a private copy.</returns>
    public async Task<string> ManifestAsync(CrabManifest manifest)
    {
        string token = await StoreAsync(manifest.GuildId, "manifest", manifest, manifest.ExpiresUtc);
        return $"cr3:open:{token}";
    }

    /// <summary>Reads an unexpired manifest from its original guild and channel.</summary>
    /// <param name="token">Opaque dispatch reference.</param>
    /// <param name="guild">Invoking guild.</param>
    /// <param name="channel">Channel containing the public result.</param>
    /// <returns>The original manifest, still requiring a revision check before showing names.</returns>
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

    /// <summary>Stores a viewer-bound paging session without extending its expiry.</summary>
    /// <param name="view">History cutoff or reference to a frozen manifest.</param>
    /// <returns>Opaque session token for the page buttons.</returns>
    public Task<string> ViewAsync(View view) => StoreAsync(view.GuildId, view.Kind, view, view.ExpiresUtc);

    /// <summary>Authenticates the session and validates the current page before navigation.</summary>
    /// <param name="kind">History or manifest page key namespace.</param>
    /// <param name="token">Opaque session reference.</param>
    /// <param name="guild">Invoking guild.</param>
    /// <param name="channel">Originating channel.</param>
    /// <param name="user">Member clicking the private button.</param>
    /// <param name="page">Zero-based page displayed on the button.</param>
    /// <returns>An unexpired view belonging to this member in this channel.</returns>
    public async Task<View> ReadViewAsync(string kind, string token, ulong guild, ulong channel, ulong user, int page)
    {
        if (kind is not ("history" or "manifest-page"))
            throw new BotCommandException(Forbidden);

        RedisValue value = await Cache.StringGetAsync(Key(guild, kind, token));
        string expired = string.Equals(kind, "history", StringComparison.Ordinal) ? Expired : Eaten;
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
        // Pre-Act offers lack a reservation. Let them expire without consuming them or invalidating private pages.
        int version = string.Equals(kind, "offer", StringComparison.Ordinal) ? 4 : 3;
        return $"{environment.EnvironmentName}:{guild}:crabs:v{version}:{token}:{kind}";
    }

    private async Task<string> StoreAsync<T>(ulong guild, string kind, T data, DateTimeOffset deadline)
    {
        if (deadline <= clock.GetUtcNow())
            throw new BotCommandException(Expired);

        string token = Guid.NewGuid().ToString("N");

        bool saved = await Cache.StringSetAsync(
            Key(guild, kind, token),
            JsonSerializer.Serialize(data),
            deadline.UtcDateTime,
            ValueCondition.NotExists);

        return saved ? token : throw new BotCommandException(Unavailable);
    }

    /// <summary>Authority for one private set of page controls.</summary>
    /// <param name="GuildId">Guild where the page opened.</param>
    /// <param name="ChannelId">Channel where the page opened.</param>
    /// <param name="Viewer">Only member authorised to turn pages.</param>
    /// <param name="ExpiresUtc">Session deadline, bounded by the manifest expiry for expeditions.</param>
    /// <param name="Count">Manifest row count or highest appointment included in history.</param>
    /// <param name="Manifest">Opaque manifest reference, null for a history view.</param>
    public sealed record View(ulong GuildId, ulong ChannelId, ulong Viewer, DateTimeOffset ExpiresUtc, long Count, string? Manifest)
    {
        /// <summary>Valkey key suffix that separates history and manifest pages.</summary>
        public string Kind => Manifest is null ? "history" : "manifest-page";

        /// <summary>Number of pages for the original count and this record type.</summary>
        public int Pages => PageCount(Count, Manifest is null ? CrabRecords.History.PageSize : CrabManifest.PageSize);

        /// <summary>Resolves a navigation action without allowing movement past either end.</summary>
        /// <param name="page">Current zero-based page.</param>
        /// <param name="action">First, previous, next, or last action from the component.</param>
        /// <returns>Destination page. Invalid actions and boundary crossings are refused.</returns>
        public int Turn(int page, string action) => action switch
        {
            "first" when page > 0 => 0,
            "prev" when page > 0 => page - 1,
            "next" when page < Pages - 1 => page + 1,
            "last" when page < Pages - 1 => Pages - 1,
            _ => throw new BotCommandException(Forbidden),
        };

        /// <summary>Checks a click against the stored view and original bounds.</summary>
        /// <param name="kind">Requested control namespace.</param>
        /// <param name="guild">Invoking guild.</param>
        /// <param name="channel">Originating channel.</param>
        /// <param name="user">Member using the button.</param>
        /// <param name="page">Zero-based current page.</param>
        /// <returns>True only for the original viewer, location, kind, and an existing page.</returns>
        public bool Allows(string kind, ulong guild, ulong channel, ulong user, int page) =>
            string.Equals(kind, Kind, StringComparison.Ordinal)
            && GuildId == guild
            && ChannelId == channel
            && Viewer == user
            && page >= 0
            && page < Pages;

        internal static int PageCount(long count, int size) => checked((int)(((count + size) - 1) / size));
    }
}