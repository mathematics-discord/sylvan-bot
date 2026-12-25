using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StackExchange.Redis;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Astrea;

public sealed class AstreaModule(IServiceProvider services) : SlashCommandBase
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(14);

    [MessageCommand("Ask Astrea", RunMode.Async)]
    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [CommandContextType(InteractionContextType.Guild)]
    public async Task AskAsync(IMessage message)
    {
        if (Context.Guild is not { } guild || Context.User.Id != guild.OwnerId)
        {
            await RespondAsync("Only the server owner can ask Astrea.", ephemeral: true);
            return;
        }

        await DeferAsync(ephemeral: false);

        SocketInteraction interaction = Context.Interaction;

        IDatabase database = services
            .GetRequiredService<IConnectionMultiplexer>()
            .GetDatabase();

        RedisKey pending = $"astrea:pending:{interaction.Id}";
        RedisKey response = $"astrea:response:{interaction.Id}";

        string metadata = JsonSerializer.Serialize(
            new
            {
                interactionId = interaction.Id.ToString(CultureInfo.InvariantCulture),
                guildId = guild.Id.ToString(CultureInfo.InvariantCulture),
                channelId = Context.Channel.Id.ToString(CultureInfo.InvariantCulture),
                targetMessageId = message.Id.ToString(CultureInfo.InvariantCulture),
            });

        await database.StringSetAsync(pending, metadata, Lifetime);
        Stopwatch elapsed = Stopwatch.StartNew();

        do
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            string? reply = (string?)await database.StringGetDeleteAsync(response);

            if (string.IsNullOrWhiteSpace(reply))
                continue;

            await database.KeyDeleteAsync(pending);
            string[] chunks = MessageChunker.SplitMessageIntoChunks(reply);

            await interaction.ModifyOriginalResponseAsync(properties =>
            {
                properties.Content = chunks[0];
                properties.AllowedMentions = AllowedMentions.None;
            });

            for (int i = 1; i < chunks.Length; i++)
                await FollowupAsync(chunks[i], ephemeral: false, allowedMentions: AllowedMentions.None);

            return;
        } while (elapsed.Elapsed < Lifetime);

        await interaction.DeleteOriginalResponseAsync();
    }
}