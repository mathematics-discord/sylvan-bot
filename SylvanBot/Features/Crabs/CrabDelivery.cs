using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;
using static SylvanBot.Features.Crabs.CrabPresentation;

namespace SylvanBot.Features.Crabs;

/// <summary>Delivers confirmed draws in public message order without repeating credit.</summary>
/// <param name="records">Reads current name revisions and available quota.</param>
/// <param name="controls">Issues short-lived naming and manifest controls.</param>
/// <param name="icons">Resolves application emoji, with an empty string for missing artwork.</param>
/// <param name="logger">Records delivery progress without submitted names.</param>
public sealed class CrabDelivery(CrabRecords records, CrabControls controls, CrabIcons icons, ILogger logger)
{
    /// <summary>Sends the reveal, reunions, personal best, and honours in order. Only the caller can be pinged.</summary>
    /// <param name="channel">Original gameplay channel.</param>
    /// <param name="callId">Credited interaction ID.</param>
    /// <param name="result">Confirmed dispatch and delivery facts.</param>
    /// <param name="ct">Cancels the operation during shutdown.</param>
    /// <returns>True when all public sends completed. False can mean partial delivery and never permits another draw.</returns>
    public async Task<bool> SendAsync(IMessageChannel channel, ulong callId, Accepted result, CancellationToken ct)
    {
        ILogger log = logger.ForContext("event_kind", "crab.delivery").ForContext("CallId", callId);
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

            // Keep existing manifests readable, but don't issue new ones for now.
            (ActionRowBuilder? button, var notice) = result.Deployment is RankedCrab
                ? await ControlAsync(channel.Id, callId, result, lead, ct)
                : (null, "");

            IReadOnlyDictionary<int, Crab> current = await records.OfficersAsync(guild, [lead.Crab.ServiceNumber], ct);

            step = "draw";

            foreach (var text in Messages(result, icons.Snapshot(), current, notice))
            {
                await SendAsync(channel, dispatch.SummonerId, text, ct, sent == 0 ? button : null);
                sent++;

                if (sent == 1 && button is not null && result.Deployment is RankedCrab)
                    logger.ForContext("event_kind", "crab.naming_offer")
                        .Information("Naming opportunity delivered for inspection {CallId}", callId);
            }

            step = "reunions";
            await ReunionsAsync(channel, guild, dispatch, ct);

            step = "personal best";

            if (dispatch.Record == RecordChange.Improved)
                await SendAsync(channel, dispatch.SummonerId, Best(result), ct);

            step = "honours";

            if (result.Deployment is Voyage voyage)
                await HonoursAsync(channel, guild, voyage, dispatch.SummonerId, ct);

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

        var text = $"{icons.Get(current.Rank.PortraitKey)} <@{named.NamedBy.Value}> has named {Identity(current)}.";
        await SendAsync(channel, named.NamedBy.Value, text, ct);
    }

    private static Task SendAsync(IMessageChannel channel, ulong callerId, string text, CancellationToken ct, ActionRowBuilder? button = null)
    {
        AllowedMentions mentions = new AllowedMentions { UserIds = [callerId] };
        RequestOptions options = new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit };

        if (text.Length <= DiscordConfig.MaxMessageSize)
        {
            MessageComponent? components = button is null ? null : new ComponentBuilder()
                .AddRow(button)
                .Build();

            return channel.SendMessageAsync(text, components: components, allowedMentions: mentions, options: options);
        }

        // A full reveal of 67 rank portraits can exceed the ordinary message limit.
        ComponentBuilderV2 message = new ComponentBuilderV2()
            .WithTextDisplay(text);

        if (button is not null)
            message.WithActionRow(button);

        return channel.SendMessageAsync(components: message.Build(), flags: MessageFlags.ComponentsV2, allowedMentions: mentions, options: options);
    }

    private async Task<(ActionRowBuilder? Button, string Notice)> ControlAsync(
        ulong channelId,
        ulong callId,
        Accepted result,
        RankedCrab lead,
        CancellationToken ct)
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

            if (crab.Name.HasValue || !await records.CanOfferAsync(crab.GuildId, dispatch.SummonerId, ct))
                return (null, "");

            CrabOffer offer = new CrabOffer(
                crab.GuildId,
                channelId,
                dispatch.SummonerId,
                callId,
                crab.ServiceNumber,
                crab.NameRevision,
                dispatch.Score.AchievedAtUtc.Value.AddMinutes(10));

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

    private async Task ReunionsAsync(IMessageChannel channel, ulong guild, Dispatch dispatch, CancellationToken ct)
    {
        foreach (RankedCrab[] batch in dispatch.Reunions.Chunk(16))
        {
            var numbers = batch
                .Select(row => row.Crab.ServiceNumber)
                .ToArray();

            IReadOnlyDictionary<int, Crab> live = await records.OfficersAsync(guild, numbers, ct);

            var names = batch
                .Where(row => Current(row.Crab, live))
                .Select(Identity)
                .ToArray();

            if (names.Length > 0)
            {
                var verb = names.Length == 1 ? "has" : "have";
                var text = $"{string.Join(", ", names)} {verb} returned to <@{dispatch.SummonerId}>.";
                await SendAsync(channel, dispatch.SummonerId, text, ct);
            }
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

            IReadOnlyDictionary<int, Crab> live = await records.OfficersAsync(guild, numbers, ct);

            IEnumerable<string> citations = batch
                .Select(honour => HonourText(honour, voyage, user, live, icons.Get));

            foreach (var text in Lines(citations))
                await SendAsync(channel, user, text, ct);
        }
    }
}