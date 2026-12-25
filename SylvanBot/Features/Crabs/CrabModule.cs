using SylvanBot.Application.Features.Crabs;
using SylvanBot.Interactions;
using static SylvanBot.Application.Features.Crabs.CrabSummon;

namespace SylvanBot.Features.Crabs;

/// <summary>Accepts gameplay calls privately and delivers confirmed draws publicly.</summary>
/// <param name="game">Sole writer for the draw and all credit.</param>
/// <param name="delivery">Sends the confirmed deployment.</param>
/// <param name="records">Reads guild-scoped records and live name revisions.</param>
/// <param name="controls">Authenticates dispatch references and viewer-bound sessions.</param>
/// <param name="icons">Resolves application emoji, with an empty string for missing artwork.</param>
/// <param name="clock">Dates open terms and history sessions.</param>
/// <param name="lifetime">Signals shutdown to outstanding requests.</param>
/// <param name="logger">Distinguishes refused, uncertain, accepted, and cleanup outcomes.</param>
[Group("crab2", "Call the Navy and read its service records")]
[DefaultMemberPermissions(default)]
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed partial class CrabModule(
    CrabGame game,
    CrabDelivery delivery,
    CrabRecords records,
    CrabControls controls,
    CrabIcons icons,
    TimeProvider clock,
    IHostApplicationLifetime lifetime,
    ILogger logger) : SlashCommandBase
{
    /// <summary>
    ///     Acknowledges privately, requests one draw, and removes the acknowledgement only after delivery. Cleanup failure
    ///     never repeats the call.
    /// </summary>
    [SlashCommand("call", "Call upon the crabs.")]
    public async Task CallAsync()
    {
        await DeferAsync(ephemeral: true);
        SocketInteraction interaction = Context.Interaction;
        CancellationToken ct = lifetime.ApplicationStopping;
        CrabSummon result = await game.SummonAsync(Context.Guild.Id, Context.Channel.Id, Context.User.Id, interaction.Id, interaction.CreatedAt, ct);

        if (result is Unconfirmed uncertain)
        {
            logger.Warning("Crab call {CallId} unconfirmed ({FailureType})", interaction.Id, uncertain.Error.GetType().Name);
            await ReplyToCallAsync("I could not confirm whether your call was recorded. I will not repeat the draw.");
            return;
        }

        if (result is not Accepted accepted)
        {
            string reason = result is Refusal refusal ? refusal.ToString() : result.Value.GetType().Name;
            logger.Information("Crab call {CallId} refused {Outcome}", interaction.Id, reason);
            await ReplyToCallAsync(RefusalMessage(result));
            return;
        }

        // The draw and credit are durable. Only Discord delivery remains.
        LogAccepted(interaction.Id, accepted);

        if (!await delivery.SendAsync(Context.Channel, interaction.Id, accepted, ct))
        {
            await ReplyToCallAsync("Your call was recorded, but I could not confirm delivery of every message.");
            return;
        }

        try
        {
            await DeleteOriginalResponseAsync();
        }
        catch (Exception ex)
        {
            logger.Warning("Crab call {CallId} acknowledgement cleanup failed ({FailureType})", interaction.Id, ex.GetType().Name);
        }
    }

    internal static (int Promotions, bool Succession, bool Restoration) Honours(Accepted result)
    {
        if (result.Deployment is not Voyage voyage)
            return default;

        int promotions = 0;
        Honour.Succession? change = null;

        foreach (Honour honour in voyage.Honours)
            if (honour is Promotion)
                promotions++;
            else if (honour is Honour.Succession succession)
                change = succession;

        return (promotions, change is not null, change?.IsRestoration == true);
    }

    private static string RefusalMessage(CrabSummon result) => result switch
    {
        WrongChannel wrong => $"Call upon the crabs in <#{wrong.ChannelId}>.",
        Refusal.MissingSetup => "The crabs have not been configured here.",
        Refusal.Duplicate => "This call has already been recorded.",
        Refusal.Stale => "That interaction is too old. Please use a new command.",
        NavyResult.Cooldown cooldown => CrabPresentation.Cooldown(cooldown.RetryAtUtc),
        _ => throw new ArgumentException("Expected a refused call.", nameof(result)),
    };

    private Task ReplyToCallAsync(string text) => ModifyOriginalResponseAsync(message =>
    {
        message.Content = text;
        message.AllowedMentions = AllowedMentions.None;
    });

    private void LogAccepted(ulong id, Accepted result)
    {
        string formation = result.Deployment is Voyage v ? CrabPresentation.FormationName(v.Formation, v.IsGrand) : "Inspection";
        (int promotions, bool succession, bool restoration) = Honours(result);

        logger
            .ForContext("event_kind", "crab.accepted")
            .Information(
                "Crab call {CallId} accepted {Formation} {Count} {Cp} CP {Record} {Promotions} promotions "
                + "succession {Succession} restoration {Restoration}",
                id,
                formation,
                result.Dispatch.Score.Count,
                result.Dispatch.Score.Cp,
                result.Dispatch.Record,
                promotions,
                succession,
                restoration);
    }
}