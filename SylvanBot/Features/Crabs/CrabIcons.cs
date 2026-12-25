using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

/// <summary>Maintains the application artwork used for officers, ranks, and the Gazette.</summary>
/// <param name="client">Reads the bot’s application emoji.</param>
/// <param name="logger">Reports missing artwork and refresh failures.</param>
public sealed class CrabIcons(DiscordSocketClient client, ILogger logger)
{
    private ImmutableDictionary<string, string> _icons = ImmutableDictionary<string, string>.Empty;
    private int _revision;

    internal int Revision => Volatile.Read(ref _revision);

    /// <summary>Resolves artwork without blocking a call if an emoji is missing.</summary>
    /// <param name="key">Application emoji name.</param>
    /// <returns>Discord markup or the empty string.</returns>
    public string Get(string key) => Volatile.Read(ref _icons).GetValueOrDefault(key, string.Empty);

    /// <summary>
    ///     Replaces the artwork snapshot after a successful fetch and signals a board refresh. A failed fetch leaves
    ///     existing artwork intact.
    /// </summary>
    public async Task RefreshAsync()
    {
        try
        {
            IReadOnlyCollection<Emote> emotes = await client.GetApplicationEmotesAsync();

            ImmutableDictionary<string, string> icons = emotes
                .ToImmutableDictionary(emote => emote.Name, emote => emote.ToString(), StringComparer.Ordinal);

            Volatile.Write(ref _icons, icons);
            Interlocked.Increment(ref _revision);

            if (!icons.ContainsKey("crab_seal"))
                logger.Warning("Crab application emoji {EmojiKey} is missing", "crab_seal");

            for (int grade = 0; grade <= 10; grade++)
            {
                CrabRank rank = CrabRank.ForGrade(grade);

                foreach (string key in new[] { rank.PortraitKey, rank.SleeveKey })
                    if (!icons.ContainsKey(key))
                        logger.Warning("Crab application emoji {EmojiKey} is missing", key);
            }
        }
        catch (Exception ex)
        {
            logger.Warning("Could not refresh crab application emoji ({FailureType})", ex.GetType().Name);
        }
    }

    internal Func<string, string> Snapshot()
    {
        ImmutableDictionary<string, string> icons = Volatile.Read(ref _icons);
        return key => icons.GetValueOrDefault(key, string.Empty);
    }
}