using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    /// <summary>Records a unique creation intent before contacting Discord or binds the role before restoring grants.</summary>
    public async Task SaveGazetteRoleAsync(CrabSettings observed, Guid? creation, ulong? roleId, CancellationToken ct)
    {
        if (creation.HasValue == roleId.HasValue)
            throw new ArgumentException("A Gazette role is either reserved or bound.");

        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabSettings? settings = await db.CrabSettings.FindAsync([observed.GuildId], ct);

            if (settings is null || settings.GazetteRoleId != observed.GazetteRoleId || settings.GazetteRoleCreation != observed.GazetteRoleCreation)
                throw new InvalidOperationException("Gazette role changed during provisioning.");

            settings.GazetteRoleCreation = creation;
            settings.GazetteRoleId = roleId;
            await db.SaveChangesAsync(ct);
            observed.GazetteRoleCreation = creation;
            observed.GazetteRoleId = roleId;
        }
        finally
        {
            _writer.Release();
        }
    }

    /// <summary>Accepts a button choice only while its verified issue and destination are still current.</summary>
    public async Task<bool> SubscribeAsync(ulong guild, CrabPublication.Post verified, ulong user, bool subscribe, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabSettings? settings = await db.CrabSettings.FindAsync([guild], ct);

            if (settings is null || !CrabPublication.Read(settings.Publication).Accepts(settings.BoardChannelId, verified))
                return false;

            GazetteSubscriber? prior = await db.GazetteSubscribers.FindAsync([guild, user], ct);
            GazetteSubscriber choice = GazetteSubscriber.Request(guild, user, subscribe, prior?.Revision ?? 0);
            await SaveSubscriberAsync(db, prior, choice, ct);
            Refresh(guild, RefreshScope.Configuration);
            return true;
        }
        finally
        {
            _writer.Release();
        }
    }

    /// <summary>Checks the binding and exact button revision immediately before changing a member’s role.</summary>
    public async Task<bool> StillRequestedAsync(GazetteSubscriber request, ulong roleId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await db.GazetteSubscribers
            .Where(row => row.GuildId == request.GuildId && row.UserId == request.UserId)
            .Where(row => row.Revision == request.Revision && row.Subscribed == request.Subscribed)
            .AnyAsync(row => db.CrabSettings.Any(guild => guild.GuildId == row.GuildId && guild.GazetteRoleId == roleId), ct);
    }

    /// <summary>
    /// Reconciles a confirmed single-role change, departure, or verified manual grant. A later button choice or
    /// replacement binding always wins over an in-flight observation.
    /// </summary>
    public async Task ObserveSubscriberAsync(
        ulong roleId,
        GazetteSubscriber observed,
        bool present,
        bool holdsRole,
        bool externalRemoval,
        CancellationToken ct)
    {
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabSettings? settings = await db.CrabSettings.FindAsync([observed.GuildId], ct);

            if (settings?.GazetteRoleId != roleId)
                return;

            GazetteSubscriber? current = await db.GazetteSubscribers.FindAsync([observed.GuildId, observed.UserId], ct);

            if (!observed.CanRecord(current is null ? default : new Optional<GazetteSubscriber>(current), holdsRole))
                return;

            Optional<GazetteSubscriber> next = observed.Observe(roleId, present, holdsRole, externalRemoval);
            await SaveSubscriberAsync(db, current, next, ct);
        }
        finally
        {
            _writer.Release();
        }
    }

    private static async Task SaveSubscriberAsync(
        BotDbContext db,
        GazetteSubscriber? prior,
        Optional<GazetteSubscriber> updated,
        CancellationToken ct)
    {
        if (updated.TryGet(out GazetteSubscriber? row))
        {
            if (prior is null)
                db.GazetteSubscribers.Add(row);
            else
                db.Entry(prior).CurrentValues.SetValues(row);
        }
        else if (prior is not null)
            db.GazetteSubscribers.Remove(prior);

        await db.SaveChangesAsync(ct);
    }
}
