using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SylvanBot.Application.Features.Activity;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Features.RoleReactions;

namespace SylvanBot.Features.Activity;

[UsedImplicitly]
public sealed class ActivityService(IDbContextFactory<BotDbContext> contexts, DiscordSocketClient client)
{
    private readonly ConcurrentDictionary<ulong, SemaphoreSlim> _gates = new ConcurrentDictionary<ulong, SemaphoreSlim>();

    public static decimal Award(decimal weight, decimal recent, long cap) => cap == 0 ? weight : Math.Min(weight, Math.Max(val1: 0, cap - recent));

    public static decimal ResolveWeight(IReadOnlyDictionary<ulong, decimal> weights, ulong channelId, ulong parentId, ulong? categoryId)
    {
        if (weights.TryGetValue(channelId, out decimal weight)
            || weights.TryGetValue(parentId, out weight)
            || (categoryId.HasValue && weights.TryGetValue(categoryId.Value, out weight)))
            return weight;

        return 1m;
    }

    public async Task RunAsync(ulong guildId, Func<BotDbContext, Task> action, CancellationToken ct)
    {
        SemaphoreSlim gate = _gates.GetOrAdd(guildId, _ => new SemaphoreSlim(initialCount: 1, maxCount: 1));
        await gate.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            await action(db);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<decimal> GetScoreAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.ActivityMembers
            .Where(row => row.GuildId == guildId && row.UserId == userId)
            .Select(row => row.Xp)
            .SingleOrDefaultAsync(ct);
    }

    public async Task SetScoreAsync(SocketGuild guild, ulong userId, long value, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        IQueryable<ActivityMember> member = db.ActivityMembers
            .Where(row => row.GuildId == guild.Id && row.UserId == userId);

        bool exists = await member.AnyAsync(ct);

        if (exists || !await AddMemberAsync(db, guild.Id, userId, value, ct))
        {
            int updated = await member
                .Where(row => !row.OptedOut || value == 0)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Xp, value), ct);

            if (updated == 0)
                throw new BotCommandException("This user has opted out of activity XP. Their score must stay at zero.");
        }

        try
        {
            await ReconcileScoreAsync(db, guild, userId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new BotCommandException("XP was saved, but the activity roles could not be updated.", ex);
        }
    }

    public async Task ObserveAsync(SocketUserMessage message, CancellationToken ct)
    {
        if (message.Channel is not SocketGuildChannel channel)
            return;

        await RunAsync(
            channel.Guild.Id,
            async db =>
            {
                ActivitySettings? settings = await db.ActivitySettings.FindAsync([channel.Guild.Id], ct);

                if (settings is null || settings.Role1Id == 0)
                    return;

                ActivityMember? member = await db.ActivityMembers.FindAsync([channel.Guild.Id, message.Author.Id], ct);

                if (member is { OptedOut: true })
                    return;

                member ??= new ActivityMember { GuildId = channel.Guild.Id, UserId = message.Author.Id, ResetAt = DateTimeOffset.MinValue };

                if (message.Timestamp <= member.ResetAt)
                    return;

                bool duplicate = await db.ActivityAwards.AnyAsync(row => row.GuildId == channel.Guild.Id && row.MessageId == message.Id, ct);

                if (duplicate)
                    return;

                SocketGuildChannel parent = channel is SocketThreadChannel thread ? thread.ParentChannel : channel;
                ulong? categoryId = parent is SocketForumChannel forum ? forum.CategoryId : (parent as SocketTextChannel)?.CategoryId;

                Dictionary<ulong, decimal> weights = await db.ActivityWeights
                    .Where(row => row.GuildId == channel.Guild.Id)
                    .ToDictionaryAsync(row => row.ChannelId, row => row.Weight, ct);

                decimal weight = ResolveWeight(weights, channel.Id, parent.Id, categoryId);
                DateTimeOffset now = DateTimeOffset.UtcNow;
                DateTimeOffset cutoff = now.AddHours(-24);

                decimal recent = await db.ActivityAwards
                    .Where(row => row.GuildId == channel.Guild.Id && row.UserId == member.UserId && row.AwardedAt > cutoff)
                    .SumAsync(row => row.Xp, ct);

                decimal xp = Award(weight, recent, settings.MaxDaily);

                bool newMember = db.Entry(member).State == EntityState.Detached;

                if (newMember || xp > 0)
                {
                    await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);

                    if (newMember)
                        await AddMemberAsync(db, channel.Guild.Id, member.UserId, xp: 0m, ct);

                    if (xp > 0)
                    {
                        await db.ActivityMembers
                            .Where(row => row.GuildId == channel.Guild.Id && row.UserId == member.UserId)
                            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Xp, row => row.Xp + xp), ct);

                        RecordAward(db, member, message.Id, now, xp);
                        await db.SaveChangesAsync(ct);
                    }

                    await transaction.CommitAsync(ct);
                }

                await ReconcileScoreAsync(db, channel.Guild, member.UserId, ct, useCachedUser: true);
            },
            ct);
    }

    internal static async Task<bool> AddMemberAsync(BotDbContext db, ulong guildId, ulong userId, decimal xp, CancellationToken ct)
    {
        ActivityMember member = new ActivityMember { GuildId = guildId, UserId = userId, Xp = xp };
        db.ActivityMembers.Add(member);

        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.UniqueViolation,
                                               ConstraintName: "PK_activity_members",
                                           })
        {
            // Another writer created this member first. Use its row for the update.
            db.Entry(member).State = EntityState.Detached;
            return false;
        }
    }

    internal async Task ReconcileScoreAsync(BotDbContext db, SocketGuild guild, ulong userId, CancellationToken ct, bool useCachedUser = false)
    {
        ActivitySettings settings = await db.ActivitySettings.FindAsync([guild.Id], ct) ?? new ActivitySettings();

        IQueryable<ActivityMember> memberQuery = db.ActivityMembers
            .AsNoTracking()
            .Where(row => row.GuildId == guild.Id && row.UserId == userId);

        ActivityMember member = await memberQuery.SingleAsync(ct);

        while (true)
        {
            ulong desired = DesiredRole(member, settings);

            if (desired == 0 && settings.Role1Id == 0 && member.AssignedRoleId == 0)
                return;

            IGuildUser? user = useCachedUser && desired == member.AssignedRoleId ? guild.GetUser(userId) : null;
            user ??= await client.Rest.GetGuildUserAsync(guild.Id, userId, new RequestOptions { CancelToken = ct });

            if (user is null)
                return;

            await ApplyRoleAsync(guild, user, member, settings, desired, ct);

            await memberQuery
                .Where(row => row.AssignedRoleId != desired)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.AssignedRoleId, desired), ct);

            member = await memberQuery.SingleAsync(ct);

            if (DesiredRole(member, settings) == desired)
                return;

            useCachedUser = false;
        }
    }

    private static ulong DesiredRole(ActivityMember member, ActivitySettings settings)
    {
        if (member.OptedOut || settings.Role1Id == 0)
            return 0;

        if (member.Xp >= settings.Role1Score)
            return settings.Role1Id;

        return member.Xp >= settings.Role2Score ? settings.Role2Id : 0;
    }

    private static async Task ApplyRoleAsync(
        SocketGuild guild,
        IGuildUser user,
        ActivityMember member,
        ActivitySettings settings,
        ulong desired,
        CancellationToken ct)
    {
        RequestOptions options = new RequestOptions { CancelToken = ct, AuditLogReason = "Activity XP role update" };

        if (desired != 0 && !user.RoleIds.Contains(desired))
        {
            SocketRole role = guild.GetRole(desired) ?? throw new BotCommandException("An activity role no longer exists.");
            DotNext.Optional<string> error = RoleReactionPolicy.ValidateRole(guild, role);

            if (error.HasValue)
                throw new BotCommandException(error.Value);

            await user.AddRoleAsync(desired, options);
        }

        ulong[] candidates = [settings.Role1Id, settings.Role2Id, member.AssignedRoleId];

        ulong[] remove = candidates
            .Distinct()
            .Where(id => id != 0 && id != desired && user.RoleIds.Contains(id))
            .ToArray();

        if (remove.Length > 0)
            await user.RemoveRolesAsync(remove, options);
    }

    private static void RecordAward(BotDbContext db, ActivityMember member, ulong messageId, DateTimeOffset awardedAt, decimal xp)
    {
        db.ActivityAwards.Add(
            new ActivityAward
            {
                GuildId = member.GuildId,
                UserId = member.UserId,
                MessageId = messageId,
                AwardedAt = awardedAt,
                Xp = xp,
            });
    }
}