using Microsoft.EntityFrameworkCore;
using Npgsql;
using SylvanBot.Application.Infrastructure.Data;
using static SylvanBot.Application.Features.Crabs.CrabSummon;
using static SylvanBot.Application.Features.Crabs.NavyResult;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    private readonly Random _draws = draws ?? Random.Shared;

    public async Task<CrabSetup> ConfigureAsync(ulong guildId, ulong gameplayChannelId, ulong boardChannelId, CancellationToken ct)
    {
        await _calls.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            DateTimeOffset now = NowUtc();
            ArgumentOutOfRangeException.ThrowIfZero(guildId);
            ArgumentOutOfRangeException.ThrowIfZero(gameplayChannelId);
            ArgumentOutOfRangeException.ThrowIfZero(boardChannelId);

            if (gameplayChannelId == boardChannelId)
                return CrabSetup.SameChannel;

            var occupied = await db.AnnouncementSettings
                .AnyAsync(row => row.ChannelId == gameplayChannelId || row.ChannelId == boardChannelId, ct);

            if (occupied)
                return CrabSetup.AnnouncementConflict;

            CrabSettings? settings = await db.CrabSettings.FindAsync([guildId], ct);
            if (settings is null)
            {
                settings = new CrabSettings { GuildId = guildId };
                db.CrabSettings.Add(settings);
            }

            var commissioning = settings.CommissionedAtUtc is null;
            (Navy navy, _) = await LoadNavyAsync(db, settings, now, ct);
            if (commissioning)
                db.Crabs.AddRange(navy.Personnel.ToArray());

            settings.GameplayChannelId = gameplayChannelId;
            settings.BoardChannelId = boardChannelId;
            await db.SaveChangesAsync(ct);
            return CrabSetup.Configured;
        }
        finally
        {
            _calls.Release();
        }
    }

    public async Task<CrabSummon> SummonAsync(
        ulong guildId,
        ulong channelId,
        ulong summonerId,
        ulong interactionId,
        DateTimeOffset createdAtUtc,
        CancellationToken ct)
    {
        await _calls.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            DateTimeOffset now = NowUtc();
            CrabSettings? settings = await db.CrabSettings.FindAsync([guildId], ct);
            if (settings is not { GameplayChannel: > 0 })
                return Refusal.MissingSetup;

            if (settings.GameplayChannel != channelId)
                return Refusal.WrongChannel;

            CrabPlayer? player = await db.CrabPlayers.FindAsync([guildId, summonerId], ct);
            if (player?.LastInteractionId == interactionId)
                return Refusal.Duplicate;

            NavyCall call = player is null
                ? new NavyCall(summonerId, now)
                : new NavyCall(summonerId, now, player.LastInvokedAt, player.Best);

            if (call.CheckCooldown().TryGet(out Cooldown? cooldown))
                return cooldown;

            if (createdAtUtc < player?.LastInvokedAt)
                return Refusal.Stale;

            if (player is null)
            {
                player = new CrabPlayer { GuildId = guildId, UserId = summonerId };
                db.CrabPlayers.Add(player);
            }

            Accepted accepted = await ResolveAsync(db, settings, call, interactionId, ct);
            player.Accept(interactionId, now, accepted.Dispatch.PersonalBest);
            return await SaveSummonAsync(db, player, interactionId, accepted, ct);
        }
        finally
        {
            _calls.Release();
        }
    }

    private static void TrackPersonnel(BotDbContext db, bool commissioning, Navy final, CrabChange[] changes)
    {
        if (commissioning)
        {
            db.Crabs.AddRange(final.Personnel.ToArray());
            return;
        }

        foreach (CrabChange change in changes)
            db.Attach(change.Final).OriginalValues.SetValues(change.Original);
    }

    // PostgreSQL timestamps have microsecond precision. Use the same instant for dispatch, history, and recovery.
    private DateTimeOffset NowUtc()
    {
        DateTimeOffset now = clock.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private async Task<Accepted> ResolveAsync(BotDbContext db, CrabSettings settings, NavyCall call, ulong interactionId, CancellationToken ct)
    {
        var commissioning = settings.CommissionedAtUtc is null;
        (Navy navy, CrabTenure[] history) = await LoadNavyAsync(db, settings, call.NowUtc, ct);
        NavyResult result = navy.Call(call, _draws.NextDouble, _draws.Next);

        Dispatch dispatch;
        Deployment deployment;
        switch (result)
        {
            case Inspection inspection:
                dispatch = inspection.Dispatch;
                deployment = inspection.Officer;
                TrackPersonnel(db, commissioning, inspection.Navy, [inspection.Change]);
                break;

            case Expedition expedition:
                dispatch = expedition.Dispatch;
                TrackPersonnel(db, commissioning, expedition.Navy, expedition.Changes);
                foreach (Promotion promotion in expedition.DailyRegister)
                    db.CrabPromotions.Add(new CrabPromotion
                    {
                        GuildId = settings.GuildId,
                        InteractionId = interactionId,
                        ServiceNumber = promotion.Before.Crab.ServiceNumber,
                        OccurredAtUtc = call.NowUtc,
                        FromGrade = promotion.Before.Rank.Grade,
                        ToGrade = promotion.After.Rank.Grade,
                        NameRevision = promotion.Before.Crab.NameRevision,
                    });

                Optional<Accession> accession = default;
                if (expedition.Navy.Incumbent != navy.Incumbent)
                    accession = Succeed(db, history, expedition.Navy.Incumbent, interactionId, call.NowUtc);

                deployment = new Voyage(expedition.Formation, expedition.Commander, expedition.Manifest, expedition.Honours, accession);
                break;

            default:
                throw new InvalidOperationException("Eligibility changed during a single call.");
        }

        return new Accepted(dispatch, deployment, dispatch.Record == RecordChange.Improved ? call.PersonalBest : default);
    }

    private async Task<CrabSummon> SaveSummonAsync(BotDbContext db, CrabPlayer player, ulong interactionId, Accepted accepted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            await db.SaveChangesAsync(ct);
            return accepted;
        }
        catch (Exception error) when (error.GetBaseException() is not PostgresException)
        {
            // All credits and this marker share one transaction. Never repeat a draw to recover an acknowledgement.
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await using BotDbContext check = await contexts.CreateDbContextAsync(timeout.Token);
                CrabPlayer? stored = await check.CrabPlayers.FindAsync([player.GuildId, player.UserId], timeout.Token);
                var committed = stored is not null && stored.LastInteractionId == interactionId
                    && stored.LastInvokedAt == player.LastInvokedAt && stored.Best == player.Best;
                if (committed)
                    return accepted;
            }
            catch (Exception verification)
            {
                return new Unconfirmed(interactionId, new AggregateException(error, verification));
            }

            return new Unconfirmed(interactionId, error);
        }
    }
}
