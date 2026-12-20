using SylvanBot.Application.Features.Automod;
using SylvanBot.Application.Features.Crabs;
using SylvanBot.Features.Automod;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Crabs;

[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed class CrabNamingModule(
    CrabControls controls,
    CrabGame game,
    CrabDelivery delivery,
    AutomodGatewayHandler moderation,
    AutomodBanEnforcement bans,
    IHostApplicationLifetime lifetime,
    ILogger logger) : SlashCommandBase
{
    private CancellationToken Stopping => lifetime.ApplicationStopping;

    [ComponentInteraction("cr3:name:*")]
    public async Task OpenAsync(string token)
    {
        CrabOffer offer;
        try
        {
            offer = await controls.ReadOfferAsync(token, Context.Guild.Id, Context.Channel.Id, Context.User.Id, claim: false)
                .WaitAsync(TimeSpan.FromSeconds(1.5), Stopping);
        }
        catch (Exception ex)
        {
            logger.Warning("Crab naming offer unavailable or expired ({FailureType})", ex.GetType().Name);
            await RespondAsync(ex is BotCommandException refusal ? refusal.Message : CrabControls.Unavailable,
                ephemeral: true, allowedMentions: AllowedMentions.None);
            return;
        }

        await Context.Interaction.RespondWithModalAsync(CrabNameModal.Build(offer.ServiceNumber, token));
    }

    [ModalInteraction("cr3:submit:*")]
    public async Task SubmitAsync(string token, CrabNameModal modal)
    {
        await ((SocketModal)Context.Interaction).DeferLoadingAsync(ephemeral: true);
        CrabOffer offer;
        try
        {
            offer = await controls.ReadOfferAsync(token, Context.Guild.Id, Context.Channel.Id, Context.User.Id, claim: true);
        }
        catch (Exception ex)
        {
            logger.Warning("Crab offer claim refused or unconfirmed ({FailureType})", ex.GetType().Name);
            await ReplyAsync(ex is BotCommandException refusal ? refusal.Message : "I could not confirm your offer. No name or penalty was applied.");
            return;
        }

        CrabNaming verdict;
        try
        {
            DotNext.Optional<ulong[]> roles = Context.User is IGuildUser { RoleIds: { } roleIds }
                ? new DotNext.Optional<ulong[]>([.. roleIds])
                : default;
            verdict = await game.NameAsync(offer, Context.User.Id, modal.Name, roles, Stopping);
        }
        catch (Exception ex)
        {
            logger.Warning("Crab naming decision unavailable for call {CallId} ({FailureType})", offer.CallId, ex.GetType().Name);
            await ReplyAsync("I could not confirm the naming result. Check the service record before trying again.");
            return;
        }

        switch (verdict)
        {
            case Crab named:
                await AnnounceAsync(named, offer.CallId);
                break;
            case AutomodRule rule:
                await EnforceAsync(rule, offer);
                break;
            case CrabNaming.Refusal refusal:
                await RejectAsync(offer, refusal);
                break;
        }
    }

    private async Task AnnounceAsync(Crab named, ulong callId)
    {
        logger.Information("Crab named {ServiceNumber} for call {CallId} revision {Revision}", named.ServiceNumber, callId, named.NameRevision);
        try
        {
            await delivery.AnnounceNameAsync(Context.Channel, named, Stopping);
        }
        catch (Exception ex)
        {
            logger.Warning("Crab naming announcement failed for call {CallId} ({FailureType})", callId, ex.GetType().Name);
            await ReplyAsync("The name was saved, but I could not confirm the announcement.");
            return;
        }

        await ReplyAsync($"Name recorded for № {named.ServiceNumber:D4}.");
    }

    private async Task RejectAsync(CrabOffer offer, CrabNaming.Refusal refusal)
    {
        logger.Information("Crab name declined for call {CallId} {Outcome}", offer.CallId, refusal);
        var message = refusal switch
        {
            CrabNaming.Refusal.Format => "Use 1–32 letters A–Z or a–z, with a single space or hyphen between words.",
            CrabNaming.Refusal.Inconclusive => "I could not complete the AutoMod check. No penalty was applied.",
            CrabNaming.Refusal.Quota => "You already have 16 names in this server.",
            _ => "That offer is no longer valid.",
        };

        MessageComponent? button = null;
        if (refusal is CrabNaming.Refusal.Format or CrabNaming.Refusal.Inconclusive)
            try
            {
                var token = await controls.OfferAsync(offer);
                button = new ComponentBuilder().WithButton("Try again", token).Build();
            }
            catch (Exception ex)
            {
                logger.Warning("Crab retry unavailable for call {CallId} ({FailureType})", offer.CallId, ex.GetType().Name);
                message += " The retry control is unavailable.";
            }

        await ReplyAsync(message, button);
    }

    private async Task EnforceAsync(AutomodRule rule, CrabOffer offer)
    {
        var id = Context.Interaction.Id;
        var reason = CrabNameModal.AuditReason(rule.Id, id);
        AutomodOutcome outcome;
        try
        {
            outcome = rule.Action switch
            {
                AutomodAction.Ban => await bans.BanAsync(offer.GuildId, offer.SummonerId, null, rule, reason, Stopping, interactionId: id),
                AutomodAction.Mute => await moderation.MuteAsync(offer.GuildId, offer.SummonerId, null, rule, reason, Stopping),
                _ => AutomodOutcome.Skipped,
            };
        }
        catch (Exception ex)
        {
            outcome = AutomodOutcome.Failed;
            logger.Warning("Crab naming enforcement failed for interaction {InteractionId} ({FailureType})", id, ex.GetType().Name);
        }

        var level = outcome is AutomodOutcome.Applied or AutomodOutcome.Covered
            ? Serilog.Events.LogEventLevel.Information
            : Serilog.Events.LogEventLevel.Warning;
        logger.Write(level,
            "Crab AutoMod {Outcome} {Action} guild {GuildId} user {UserId} rule {RuleId} interaction {InteractionId} call {CallId}",
            outcome, rule.Action, offer.GuildId, offer.SummonerId, rule.Id, id, offer.CallId);
        await ReplyAsync("AutoMod rejected this name. The officer remains unnamed.");
    }

    private Task ReplyAsync(string text, MessageComponent? button = null) => ModifyOriginalResponseAsync(message =>
    {
        message.Content = text;
        message.AllowedMentions = AllowedMentions.None;
        if (button is not null)
            message.Components = button;
    });
}
