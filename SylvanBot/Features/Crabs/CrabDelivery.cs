using Discord.WebSocket;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

/// <summary>Delivers confirmed draws in public message order without repeating credit.</summary>
/// <param name="client">Provides cached Discord usernames for silent credits.</param>
/// <param name="records">Reads current name revisions.</param>
/// <param name="controls">Issues short-lived naming and manifest controls.</param>
/// <param name="icons">Resolves application emoji, with an empty string for missing artwork.</param>
/// <param name="logger">Records delivery progress without submitted names.</param>
public sealed class CrabDelivery(DiscordSocketClient client, CrabRecords records, CrabControls controls, CrabIcons icons, ILogger logger)
{
    /// <summary>Pings the caller in the result and the named officer’s human namer in each subsequent honour.</summary>
    /// <param name="channel">Original gameplay channel.</param>
    /// <param name="callId">Credited interaction ID.</param>
    /// <param name="result">Confirmed dispatch and delivery facts.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>True when all public sends completed. False can mean partial delivery and never permits another draw.</returns>
    public async Task<bool> SendAsync(IMessageChannel channel, ulong callId, Accepted result, CancellationToken ct)
    {
        ILogger log = logger
            .ForContext("event_kind", "crab.delivery")
            .ForContext("CallId", callId);
        var step = "control";
        var sent = 0;

        try
        {
            Dispatch dispatch = result.Dispatch;

            RankedCrab lead = result.Deployment switch
            {
                RankedCrab inspected => inspected,
                Voyage expedition => expedition.Commander,
            };

            var guild = lead.Crab.GuildId;

            (ActionRowBuilder? button, var notice) = await ControlAsync(channel.Id, callId, result, lead);

            int[] numbers = dispatch.Reunions
                .Select(member => member.Crab.ServiceNumber)
                .Append(lead.Crab.ServiceNumber)
                .Distinct()
                .ToArray();

            IReadOnlyDictionary<int, Crab> current = await records.OfficersAsync(guild, numbers, ct);

            step = "draw";
            CrabBoardMembers members = CrabBoardMembers.FromSocket(client, guild);
            CrabResult draw = CrabResult.Render(result, icons.Snapshot(), current, notice, members);

            await channel.SendMessageAsync(
                components: draw.Build(button),
                flags: MessageFlags.ComponentsV2,
                allowedMentions: new AllowedMentions { UserIds = [dispatch.SummonerId] },
                options: Options(ct));

            sent++;

            if (button is not null && result.Deployment is RankedCrab)
                logger
                    .ForContext("event_kind", "crab.naming_offer")
                    .Information("Naming opportunity delivered for inspection {CallId}", callId);

            step = "honours";

            if (result.Deployment is Voyage voyage)
                await HonoursAsync(channel, guild, voyage, dispatch.SummonerId, members, ct);

            log.Information("Crab delivery {Outcome} after {DrawBatches} batches", "delivered", sent);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(
                "Crab delivery {Outcome} at {Step} after {DrawBatches} batches ({FailureType})",
                "unconfirmed",
                step,
                sent,
                ex.GetType().Name);

            return false;
        }
    }

    /// <summary>Announces a saved assignment only while its name revision remains current.</summary>
    /// <param name="channel">Gameplay channel of the inspection.</param>
    /// <param name="named">Officer returned by the confirmed name save.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    public async Task AnnounceNameAsync(IMessageChannel channel, Crab named, CancellationToken ct)
    {
        DotNext.Optional<RankedCrab> officer = await records.OfficerAsync(named.GuildId, named.ServiceNumber, ct);

        if (!officer.TryGet(out RankedCrab? current) || current.Crab.NameRevision != named.NameRevision || !current.Crab.Name.HasValue)
            return;

        var namer = CrabBoardMembers.FromSocket(client, named.GuildId)
            .Namer(named.NamedBy.Value);
        var text = $"{icons.Get(current.Rank.PortraitKey)} {namer} has named {Identity(current)}. The officer has taken the watch.";
        await channel.SendMessageAsync(text, allowedMentions: AllowedMentions.None, flags: MessageFlags.SuppressNotification, options: Options(ct));
    }

    private static RequestOptions Options(CancellationToken ct) =>
        new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit };

    private async Task<(ActionRowBuilder? Button, string Notice)> ControlAsync(
        ulong channelId,
        ulong callId,
        Accepted result,
        RankedCrab lead)
    {
        try
        {
            Dispatch dispatch = result.Dispatch;

            if (result.Deployment is Voyage voyage)
            {
                CrabManifest manifest = CrabManifest.Freeze(channelId, callId, dispatch, voyage);
                var token = await controls.ManifestAsync(manifest);

                return (new ActionRowBuilder().WithButton("View expedition manifest", token), "");
            }

            Crab crab = lead.Crab;

            if (crab.OfferId != callId || crab.OfferExpiresUtc is not { } deadline)
                return (null, "");

            CrabOffer offer = new CrabOffer(
                crab.GuildId,
                channelId,
                dispatch.SummonerId,
                callId,
                crab.ServiceNumber,
                crab.NameRevision,
                deadline);

            var id = await controls.OfferAsync(offer);

            return (new ActionRowBuilder().WithButton("Give them a name", id), "");
        }
        catch (Exception ex)
        {
            logger
                .ForContext("event_kind", "crab.control_unavailable")
                .Warning(
                    "Crab {Control} unavailable for {CallId} ({FailureType})",
                    result.Deployment is RankedCrab ? "naming" : "manifest",
                    callId,
                    ex.GetType().Name);

            return (null, "\nTemporary controls are unavailable for this call.");
        }
    }

    private async Task HonoursAsync(IMessageChannel channel, ulong guild, Voyage voyage, ulong user, CrabBoardMembers members, CancellationToken ct)
    {
        foreach (Honour[] batch in voyage.Honours.Chunk(3))
        {
            int[] numbers = batch
                .SelectMany(honour => honour switch
                {
                    Honour.Succession succession => new[] { succession.Outgoing.Crab.ServiceNumber, succession.Incoming.Crab.ServiceNumber },
                    Promotion promotion => [promotion.After.Crab.ServiceNumber],
                })
                .ToArray();

            IReadOnlyDictionary<int, Crab> live = await records.OfficersAsync(guild, numbers, ct);

            foreach (Notice notice in Honours(batch, voyage, user, live, icons.Get, members))
            {
                var silent = notice.Users.Length == 0;
                await channel.SendMessageAsync(
                    notice.Text,
                    allowedMentions: silent ? AllowedMentions.None : new AllowedMentions { UserIds = [.. notice.Users] },
                    flags: silent ? MessageFlags.SuppressNotification : MessageFlags.None,
                    options: Options(ct));
            }
        }
    }
}
