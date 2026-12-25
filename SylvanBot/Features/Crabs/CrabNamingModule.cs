using Discord.Rest;
using SylvanBot.Application.Features.Automod;
using SylvanBot.Application.Features.Crabs;
using SylvanBot.Features.Automod;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Crabs;

/// <summary>Authenticates inspection controls and routes a single naming decision to announcement, enforcement, or private refusal.</summary>
/// <param name="controls">Reads and atomically consumes offers.</param>
/// <param name="game">Validates the offer and saves permitted names.</param>
/// <param name="records">Locates the current private staff destination.</param>
/// <param name="delivery">Announces confirmed assignments.</param>
/// <param name="moderation">Applies the shared timeout policy.</param>
/// <param name="bans">Records and requests bans for naming interactions.</param>
/// <param name="lifetime">Signals shutdown to outstanding requests.</param>
/// <param name="logger">Records identifiers and outcomes without submitted text.</param>
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed class CrabNamingModule(
    CrabControls controls,
    CrabGame game,
    CrabRecords records,
    CrabDelivery delivery,
    AutomodGatewayHandler moderation,
    AutomodBanEnforcement bans,
    IHostApplicationLifetime lifetime,
    ILogger logger) : SlashCommandBase
{
    private CancellationToken Stopping => lifetime.ApplicationStopping;

    /// <summary>Checks caller and location without consuming the offer, then presents the naming form.</summary>
    /// <param name="token">Opaque reference from the inspection or retry button.</param>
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

            await RespondAsync(
                ex is BotCommandException refusal ? refusal.Message : CrabControls.Unavailable,
                ephemeral: true,
                allowedMentions: AllowedMentions.None);

            return;
        }

        await Context.Interaction.RespondWithModalAsync(CrabNameModal.Build(offer.ServiceNumber, token));
    }

    /// <summary>
    ///     Consumes an authenticated offer before screening. Failed or uncertain enforcement requests private staff review
    ///     without repeating the sanction.
    /// </summary>
    /// <param name="token">Original offer reference supplied by the modal.</param>
    /// <param name="modal">Form containing the untouched name.</param>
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

        logger
            .ForContext("event_kind", "crab.naming_submission")
            .Information("Crab naming submission for call {CallId}", offer.CallId);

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

        await ReplyAsync($"Name recorded for {CrabPresentation.Number(named.ServiceNumber)}.");
    }

    private async Task RejectAsync(CrabOffer offer, CrabNaming.Refusal refusal)
    {
        logger.Information("Crab name declined for call {CallId} {Outcome}", offer.CallId, refusal);

        string message = refusal switch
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
                string token = await controls.OfferAsync(offer);

                button = new ComponentBuilder()
                    .WithButton("Try again", token)
                    .Build();
            }
            catch (Exception ex)
            {
                logger
                    .ForContext("event_kind", "crab.control_unavailable")
                    .Warning("Crab {Control} unavailable for {CallId} ({FailureType})", "retry", offer.CallId, ex.GetType().Name);

                message += " The retry control is unavailable.";
            }

        await ReplyAsync(message, button);

        if (button is not null)
            logger
                .ForContext("event_kind", "crab.naming_retry")
                .Information("Crab naming retry delivered for call {CallId}", offer.CallId);
    }

    private async Task EnforceAsync(AutomodRule rule, CrabOffer offer)
    {
        ulong id = Context.Interaction.Id;
        string reason = CrabNameModal.AuditReason(rule.Id, id);
        AutomodOutcome outcome;

        try
        {
            outcome = rule.Action switch
            {
                AutomodAction.Ban => await bans.BanAsync(offer.GuildId, offer.SummonerId, messageId: null, rule, reason, Stopping, id),
                AutomodAction.Mute => await moderation.MuteAsync(offer.GuildId, offer.SummonerId, messageId: null, rule, reason, Stopping),
                _ => AutomodOutcome.Skipped,
            };
        }
        catch (Exception ex)
        {
            outcome = AutomodOutcome.Failed;
            logger.Warning("Crab naming enforcement failed for interaction {InteractionId} ({FailureType})", id, ex.GetType().Name);
        }

        if (CrabStaffNotice.Required(outcome))
            await NotifyStaffAsync(offer, rule, id, outcome);

        await ReplyAsync("AutoMod rejected this name.");
    }

    private async Task NotifyStaffAsync(CrabOffer offer, AutomodRule rule, ulong id, AutomodOutcome outcome)
    {
        ILogger log = logger
            .ForContext("event_kind", "crab.enforcement_notice")
            .ForContext("GuildId", offer.GuildId)
            .ForContext("UserId", offer.SummonerId)
            .ForContext("RuleId", rule.Id)
            .ForContext("InteractionId", id)
            .ForContext("CallId", offer.CallId)
            .ForContext("Action", rule.Action)
            .ForContext("Outcome", outcome);

        try
        {
            DotNext.Optional<ulong> destination = await records.StaffDestinationAsync(offer.GuildId, Stopping);

            if (!destination.TryGet(out ulong channelId) || channelId == offer.ChannelId)
            {
                log.Error("Crab AutoMod notice undelivered. No eligible staff tickets destination");
                return;
            }

            RequestOptions request = new RequestOptions { CancelToken = Stopping, RetryMode = RetryMode.AlwaysFail };
            RestGuild guild = await Context.Client.Rest.GetGuildAsync(offer.GuildId, request);
            RestChannel channel = await Context.Client.Rest.GetChannelAsync(channelId, request);

            if (channel is not ITextChannel text
                || text.Id != channelId
                || text.GetChannelType() != ChannelType.Text
                || !CrabStaffNotice.Private(guild, text, offer.GuildId, Context.Client.CurrentUser.Id))
            {
                log.Error("Crab AutoMod notice undelivered. Cannot verify private staff access to {ChannelId}", channelId);
                return;
            }

            if ((await records.StaffDestinationAsync(offer.GuildId, Stopping)).ValueOrDefault != channelId)
            {
                log.Error("Crab AutoMod notice undelivered. Staff destination changed during verification");
                return;
            }

            string status = rule.Action == AutomodAction.Ban ? "ban" : "timeout";

            string account = CrabBoardMembers.Profile(offer.SummonerId, Context.User.Username);

            string notice = $"**Crab naming AutoMod requires review** · {rule.Action} · {outcome}\n"
                + $"Guild {offer.GuildId} · user {account} · rule {rule.Id} · interaction {id} · call {offer.CallId}\n"
                + $"Verify the member’s current {status} status and check the Discord audit log for this interaction before intervening.";

            await text.SendMessageAsync(notice, allowedMentions: AllowedMentions.None, options: request);
            log.Warning("Crab AutoMod notice delivered to {ChannelId}", channelId);
        }
        catch (Exception ex)
        {
            log.Error("Crab AutoMod staff notice delivery unconfirmed ({FailureType})", ex.GetType().Name);
        }
    }

    private Task ReplyAsync(string text, MessageComponent? button = null) => ModifyOriginalResponseAsync(message =>
    {
        message.Content = text;
        message.AllowedMentions = AllowedMentions.None;

        if (button is not null)
            message.Components = button;
    });
}