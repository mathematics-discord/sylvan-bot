using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

public sealed class CrabIcons(DiscordSocketClient client, ILogger logger)
{
    private ImmutableDictionary<string, string> _icons = ImmutableDictionary<string, string>.Empty;

    public string Get(string key) => Volatile.Read(ref _icons).GetValueOrDefault(key, string.Empty);

    public async Task RefreshAsync()
    {
        try
        {
            var emotes = await client.GetApplicationEmotesAsync();
            ImmutableDictionary<string, string> icons = emotes
                .ToImmutableDictionary(emote => emote.Name, emote => emote.ToString(), StringComparer.Ordinal);

            Volatile.Write(ref _icons, icons);
            for (var grade = 0; grade <= 10; grade++)
            {
                CrabRank rank = CrabRank.ForGrade(grade);
                foreach (var key in new[] { rank.PortraitKey, rank.SleeveKey })
                    if (!icons.ContainsKey(key))
                        logger.Warning("Crab application emoji {EmojiKey} is missing", key);
            }
        }
        catch (Exception ex)
        {
            logger.Warning("Could not refresh crab application emoji ({FailureType})", ex.GetType().Name);
        }
    }
}
