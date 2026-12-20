using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

public sealed class CrabDelivery(CrabRecords records, CrabControls controls, CrabIcons icons, ILogger logger)
{
    public async Task<bool> SendAsync(IMessageChannel channel, ulong callId, Accepted result, CancellationToken ct)
    {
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
            (MessageComponent? button, var notice) = await ControlAsync(channel.Id, callId, result, lead, ct);
            step = "draw";
            var current = await records.OfficersAsync(guild, [lead.Crab.ServiceNumber], ct);
            var portrait = icons.Get(lead.Rank.PortraitKey);

            foreach (var text in Messages(result, portrait, current, notice))
            {
                await SendAsync(channel, text, sent == 0 ? button : null, ct);
                sent++;
            }

            step = "reunions";
            foreach (RankedCrab[] batch in dispatch.Reunions.Chunk(16))
            {
                var numbers = batch
                    .Select(row => row.Crab.ServiceNumber)
                    .ToArray();
                var live = await records.OfficersAsync(guild, numbers, ct);
                var names = batch
                    .Where(row => Current(row.Crab, live))
                    .Select(Identity)
                    .ToArray();

                if (names.Length > 0)
                {
                    var verb = names.Length == 1 ? "has" : "have";
                    await SendAsync(channel, $"{string.Join(", ", names)} {verb} returned to <@{dispatch.SummonerId}>.", null, ct);
                }
            }

            step = "personal best";
            if (dispatch.Record == RecordChange.Improved)
                await SendAsync(channel, Best(result), null, ct);

            step = "honours";
            if (result.Deployment is Voyage voyage)
                await HonoursAsync(channel, guild, voyage, dispatch.SummonerId, ct);

            return true;
        }
        catch (Exception ex)
        {
            logger.Warning("Crab delivery {CallId} stopped at {Step} after {DrawBatches} batches ({FailureType})", callId, step, sent, ex.GetType().Name);
            return false;
        }
    }

    public async Task AnnounceNameAsync(IMessageChannel channel, Crab named, CancellationToken ct)
    {
        var service = await records.InspectAsync(named.GuildId, named.ServiceNumber, ct);
        if (!service.TryGet(out CrabRecords.Service? current) || current.Officer.Crab.NameRevision != named.NameRevision)
            return;

        var text = $"{icons.Get(current.Officer.Rank.PortraitKey)} <@{named.NamedBy.Value}> has named {Identity(current.Officer)}.";
        await SendAsync(channel, text, null, ct);
    }

    private static Task SendAsync(IMessageChannel channel, string text, MessageComponent? button, CancellationToken ct) =>
        channel.SendMessageAsync(
            text: text,
            components: button,
            allowedMentions: AllowedMentions.None,
            options: new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit });

    private async Task<(MessageComponent? Button, string Notice)> ControlAsync(
        ulong channelId, ulong callId, Accepted result, RankedCrab lead, CancellationToken ct)
    {
        try
        {
            Dispatch dispatch = result.Dispatch;
            if (result.Deployment is Voyage voyage)
            {
                CrabManifest manifest = CrabManifest.Freeze(channelId, callId, dispatch, voyage);
                var token = await controls.ManifestAsync(manifest);
                return (new ComponentBuilder().WithButton("View expedition manifest", token).Build(), "");
            }

            Crab crab = lead.Crab;
            if (crab.Name.HasValue || !await records.CanOfferAsync(crab.GuildId, dispatch.SummonerId, ct))
                return (null, "");

            CrabOffer offer = new CrabOffer(
                crab.GuildId, channelId, dispatch.SummonerId, callId, crab.ServiceNumber, crab.NameRevision,
                dispatch.Score.AchievedAtUtc.Value.AddMinutes(10));
            var id = await controls.OfferAsync(offer);
            return (new ComponentBuilder().WithButton("Give them a name", id).Build(), "");
        }
        catch (Exception ex)
        {
            logger.Warning("Crab controls unavailable for {CallId} ({FailureType})", callId, ex.GetType().Name);
            return (null, "\nTemporary controls are unavailable for this call.");
        }
    }

    private async Task HonoursAsync(IMessageChannel channel, ulong guild, Voyage voyage, ulong user, CancellationToken ct)
    {
        foreach (Honour[] batch in voyage.Honours.Chunk(3))
        {
            var numbers = batch
                .SelectMany(honour => honour switch
                {
                    Honour.Succession succession => new[] { succession.Outgoing.Crab.ServiceNumber, succession.Incoming.Crab.ServiceNumber },
                    Promotion promotion => [promotion.After.Crab.ServiceNumber],
                })
                .ToArray();
            var live = await records.OfficersAsync(guild, numbers, ct);
            var citations = batch
                .Select(honour => HonourText(honour, voyage, user, live, icons.Get));
            foreach (var text in Lines(citations))
                await SendAsync(channel, text, null, ct);
        }
    }
}
