using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;
using static SylvanBot.Application.Features.Crabs.CrabSummon;
using static SylvanBot.Application.Features.Crabs.NavyResult;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    /// <summary>Checks eligibility, draws once, and commits the player, officer changes, promotions, and tenure together.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="channelId">Channel in which the command was invoked.</param>
    /// <param name="summonerId">Member requesting the draw.</param>
    /// <param name="interactionId">Discord interaction used to recognise a duplicate and verify an interrupted save.</param>
    /// <param name="createdAtUtc">Discord creation time used to reject stale requests. Credit uses the time sampled under the writer.</param>
    /// <param name="ct">Cancels normal work. Commit verification has its own bounded deadline.</param>
    /// <returns>A refusal, a confirmed call ready for delivery, or an uncertain commit. Never replay an uncertain draw.</returns>
    /// <remarks>
    /// Only <see cref="CrabSummon.Accepted"/> permits public delivery. If the commit acknowledgement is lost,
    /// a fresh context checks the interaction marker under the same writer permit. A failed check returns
    /// <see cref="CrabSummon.Unconfirmed"/> without drawing or crediting again.
    /// </remarks>
    public async Task<CrabSummon> SummonAsync(
        ulong guildId,
        ulong channelId,
        ulong summonerId,
        ulong interactionId,
        DateTimeOffset createdAtUtc,
        CancellationToken ct)
    {
        await _writer.WaitAsync(ct);

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            DateTimeOffset now = NowUtc();
            CrabSettings? settings = await db.CrabSettings.FindAsync([guildId], ct);

            if (settings is not { GameplayChannel: > 0 })
                return Refusal.MissingSetup;

            if (settings.GameplayChannel != channelId)
                return new WrongChannel(settings.GameplayChannel);

            CrabPlayer? player = await db.CrabPlayers.FindAsync([guildId, summonerId], ct);

            if (player?.LastInteractionId == interactionId)
                return Refusal.Duplicate;

            NavyCall call = player is null
                ? new NavyCall(summonerId, now, InteractionId: interactionId)
                : new NavyCall(summonerId, now, player.LastInvokedAt, player.Best, interactionId);

            if (call.CheckCooldown().TryGet(out Cooldown? cooldown))
                return cooldown;

            if (createdAtUtc < player?.LastInvokedAt)
                return Refusal.Stale;

            if (player is null)
            {
                player = new CrabPlayer { GuildId = guildId, UserId = summonerId };
                db.CrabPlayers.Add(player);
            }

            Accepted prepared = await PrepareSummonAsync(db, settings, call, ct);
            player.Accept(interactionId, now, prepared.Dispatch.PersonalBest);
            return await SaveSummonAsync(db, player, interactionId, prepared, ct);
        }
        finally
        {
            _writer.Release();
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
            db.Attach(change.Final)
                .OriginalValues.SetValues(change.Original);
    }

    private static void RecordPromotions(BotDbContext db, Promotion[] promotions, ulong interactionId, DateTimeOffset now)
    {
        foreach (Promotion promotion in promotions)
        {
            Crab officer = promotion.Before.Crab;

            db.CrabPromotions.Add(
                new CrabPromotion
                {
                    GuildId = officer.GuildId,
                    InteractionId = interactionId,
                    ServiceNumber = officer.ServiceNumber,
                    OccurredAtUtc = now,
                    FromGrade = promotion.Before.Rank.Grade,
                    ToGrade = promotion.After.Rank.Grade,
                    NameRevision = officer.NameRevision,
                });
        }
    }

    private async Task<Accepted> PrepareSummonAsync(BotDbContext db, CrabSettings settings, NavyCall call, CancellationToken ct)
    {
        var commissioning = settings.CommissionedAtUtc is null;

        (Navy beforeDraw, CrabTenure open) = commissioning
            ? await CommissionAsync(db, settings, call.NowUtc, ct)
            : await LoadNavyAsync(db, settings.GuildId, ct);

        GazetteClose.BeforeChange(settings, beforeDraw, call.NowUtc);
        NavyResult draw = beforeDraw.DrawEligibleCrew(call, _draws.NextDouble, _draws.Next, ct);

        if (draw is Inspection inspection)
        {
            TrackPersonnel(db, commissioning, inspection.Navy, [inspection.Change]);
            return PrepareDelivery(inspection.Dispatch, inspection.Officer with { Crab = inspection.Change.Final });
        }

        Expedition voyage = (Expedition)draw.Value;
        TrackPersonnel(db, commissioning, voyage.Navy, voyage.Changes);
        RecordPromotions(db, voyage.DailyRegister, call.InteractionId, call.NowUtc);

        Optional<Accession> accession = default;

        if (voyage.Navy.Incumbent != beforeDraw.Incumbent)
            accession = await SucceedAsync(db, open, voyage.Navy, call.InteractionId, call.NowUtc, ct);

        Voyage report = new Voyage(voyage.Formation, voyage.Commander, voyage.Manifest, voyage.Honours, accession);
        return PrepareDelivery(voyage.Dispatch, report);

        Accepted PrepareDelivery(Dispatch dispatch, Deployment deployment)
        {
            return new Accepted(dispatch, deployment, dispatch.Record == RecordChange.Improved ? call.PersonalBest : default);
        }
    }

    private async Task<CrabSummon> SaveSummonAsync(BotDbContext db, CrabPlayer player, ulong interactionId, Accepted accepted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            await db.SaveChangesAsync(ct);

            if (accepted.ChangesBoards)
                Refresh(player.GuildId, RefreshScope.Scores);

            return accepted;
        }
        catch (Exception error) when (MayHaveCommitted(error))
        {
            // Reconcile from durable records even if we cannot confirm the call.
            Refresh(player.GuildId);

            // All credits and this marker share one transaction. Never repeat a draw to recover an acknowledgement.
            using CancellationTokenSource timeout = new CancellationTokenSource(VerificationTimeout);

            try
            {
                await using BotDbContext check = await contexts.CreateDbContextAsync(timeout.Token);
                CrabPlayer? stored = await check.CrabPlayers.FindAsync([player.GuildId, player.UserId], timeout.Token);

                var committed = stored is not null
                    && stored.LastInteractionId == interactionId
                    && stored.LastInvokedAt == player.LastInvokedAt
                    && stored.Best == player.Best;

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
