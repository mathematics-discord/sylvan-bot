using Discord.Net;
using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.RoleReactions;
using SylvanBot.Application.Infrastructure.Data;
using static SylvanBot.Features.RoleReactions.RoleReactionInput;
using static SylvanBot.Features.RoleReactions.RoleReactionPolicy;

namespace SylvanBot.Features.RoleReactions;

using DotNext;

public sealed class RoleReactionCoordinator(
    DiscordSocketClient client,
    IDbContextFactory<BotDbContext> contextFactory,
    RoleReactionRuntime runtime,
    ILogger logger
)
{
    public async Task ProcessReactionAsync(
        ulong guildId,
        ulong channelId,
        ulong messageId,
        ulong userId,
        IEmote emote,
        bool added,
        CancellationToken ct)
    {
        SemaphoreSlim gate = runtime.ForGuild(guildId);
        await gate.WaitAsync(ct);

        try
        {
            var emojiKey = GetEmojiKey(emote);
            await using BotDbContext db = await contextFactory.CreateDbContextAsync(ct);

            RoleReaction? mapping = await db.RoleReactions
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    mapping =>
                        mapping.GuildId == guildId
                        && mapping.ChannelId == channelId
                        && mapping.MessageId == messageId
                        && mapping.EmojiKey == emojiKey,
                    cancellationToken: ct);

            if (mapping is null)
                return;

            SocketGuild? guild = client.GetGuild(guildId);

            if (guild is null)
                return;

            RequestOptions request = new RequestOptions { CancelToken = ct, AuditLogReason = $"Role reaction on message {messageId}" };

            IGuildUser? member = guild.GetUser(userId)
                                 ?? (IGuildUser?)await client.Rest.GetGuildUserAsync(guildId: guildId, id: userId, options: request);

            if (member?.IsBot != false)
                return;

            await UpdateRoleAsync(guild: guild, member: member, mapping: mapping, added: added, request: request);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task UpdateRoleAsync(SocketGuild guild, IGuildUser member, RoleReaction mapping, bool added, RequestOptions request)
    {
        SocketRole? role = guild.GetRole(mapping.RoleId);

        Optional<string> roleError = role switch
        {
            null => new Optional<string>("The target must be an existing, ordinary role other than @everyone."),
            _ when added => ValidateRole(guild: guild, role: role),
            _ => ValidateManageableRole(guild: guild, role: role),
        };

        if (roleError is { HasValue: true, Value: var reason })
        {
            logger.Warning(
                "Skipped role reaction in guild {GuildId} on message {MessageId} for member {UserId}, role {RoleId}: {Reason}",
                guild.Id,
                mapping.MessageId,
                member.Id,
                mapping.RoleId,
                reason);

            return;
        }

        try
        {
            if (added)

                await member.AddRoleAsync(roleId: mapping.RoleId, options: request);

            else

                await member.RemoveRoleAsync(roleId: mapping.RoleId, options: request);
        }
        catch (HttpException exception)
        {
            logger.Warning(
                exception: exception,
                "Could not update role {RoleId} for member {UserId} in guild {GuildId} from reaction on message {MessageId}",
                mapping.RoleId,
                member.Id,
                guild.Id,
                mapping.MessageId);
        }
    }
}