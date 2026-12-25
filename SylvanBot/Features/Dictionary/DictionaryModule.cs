using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Dictionary;

public sealed class DictionaryModule(HttpClient http) : SlashCommandBase
{
    [SlashCommand("dict", "Look up an English word or phrase in Wiktionary.")]
    public async Task DictionaryAsync(
        [MaxLength(EmbedBuilder.MaxTitleLength)]
        string word,
        [Summary("share", "Show the definition to everyone in this channel. Defaults to private.")]
        bool share = false)
    {
        word = word.Trim();

        if (word is "" or "." or "..")
            throw new BotCommandException("Enter a word or phrase.");

        await DeferAsync(ephemeral: !share);

        Embed entry;

        try
        {
            entry = await LookupAsync(word);
        }
        catch (BotCommandException ex)
        {
            await ModifyOriginalResponseAsync(message => message.Content = ex.Message);
            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            await ModifyOriginalResponseAsync(message => message.Content = "The dictionary is unavailable. Please try again later.");
            return;
        }

        await ModifyOriginalResponseAsync(message =>
        {
            message.Embed = entry;
            message.AllowedMentions = AllowedMentions.None;
        });
    }

    private static string Definitions(Entry[] entries)
    {
        const string more = "\n… Open the title for the full entry.";
        StringBuilder text = new StringBuilder();

        foreach (Entry entry in entries)
        {
            int number = 0;

            foreach (Sense sense in entry.Senses)
            {
                string heading = number == 0 ? $"\n**{entry.PartOfSpeech}**\n" : string.Empty;
                number++;
                string line = $"{heading}{number}. {Format.Sanitize(sense.Definition)}\n";

                if (text.Length + line.Length + more.Length > EmbedBuilder.MaxDescriptionLength)
                    return text.Append(more).ToString().Trim();

                text.Append(line);
            }
        }

        if (text.Length == 0)
            throw new BotCommandException("The dictionary has no definitions for that entry.");

        return text.ToString().Trim();
    }

    private async Task<Embed> LookupAsync(string word)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));

        Entry[] entries = await FetchAsync(word, timeout.Token);

        // Wiktionary distinguishes proper names from ordinary words.
        string lower = word.ToLowerInvariant();

        if (entries.Length == 0 && !string.Equals(word, lower, StringComparison.Ordinal))
        {
            word = lower;
            entries = await FetchAsync(word, timeout.Token);
        }

        if (entries.Length == 0)
            throw new BotCommandException("I couldn't find an English entry for that word or phrase.");

        return new EmbedBuilder()
            .WithTitle(word)
            .WithUrl($"https://en.wiktionary.org/wiki/{Uri.EscapeDataString(word.Replace(oldChar: ' ', newChar: '_'))}#English")
            .WithDescription(Definitions(entries))
            .WithFooter("Wiktionary · CC BY-SA 4.0 · via FreeDictionaryAPI.com")
            .Build();
    }

    private async Task<Entry[]> FetchAsync(string word, CancellationToken ct)
    {
        string url = $"https://freedictionaryapi.com/api/v1/entries/en/{Uri.EscapeDataString(word)}";
        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("SylvanBot/1.5 (https://github.com/mathematics-discord/sylvan-bot)");

        using HttpResponseMessage response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        Lookup? result = await response.Content.ReadFromJsonAsync<Lookup>(ct);
        return result?.Entries ?? throw new JsonException("Missing dictionary entries.");
    }

    private sealed record Lookup(Entry[] Entries);

    private sealed record Entry(
        string PartOfSpeech,
        [property: JsonRequired]
        Sense[] Senses);

    private sealed record Sense(
        [property: JsonRequired]
        string Definition);
}