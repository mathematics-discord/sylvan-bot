using System.Collections.Concurrent;
using System.Diagnostics;
using SylvanBot.Gateway;

namespace SylvanBot.Interactions;

public sealed class DiscordInteractionHandler(
    DiscordSocketClient discordClient,
    InteractionService interactionService,
    IServiceProvider services,
    InteractionDiagnostics diagnostics,
    InteractionCommandRegistrar registrar,
    ILogger logger
) : IDiscordGatewayHandler
{
    private readonly ConcurrentDictionary<ulong, Stopwatch> _interactionStopwatches = [];
    private readonly ILogger _logger = logger.ForContext<DiscordInteractionHandler>();

    public async Task InitializeAsync(CancellationToken ct)
    {
        await registrar.LoadModulesAsync();

        discordClient.InteractionCreated += HandleInteractionAsync;
        discordClient.Ready += registrar.RegisterCommandsAsync;
        discordClient.JoinedGuild += registrar.RegisterCommandsToGuildAsync;
        interactionService.InteractionExecuted += HandleInteractionExecutedAsync;
    }

    public void Unsubscribe()
    {
        discordClient.InteractionCreated -= HandleInteractionAsync;
        discordClient.Ready -= registrar.RegisterCommandsAsync;
        discordClient.JoinedGuild -= registrar.RegisterCommandsToGuildAsync;
        interactionService.InteractionExecuted -= HandleInteractionExecutedAsync;
    }

    private async Task HandleInteractionAsync(SocketInteraction interaction)
    {
        if (interaction.Type == InteractionType.ApplicationCommandAutocomplete)
        {
            // Autocomplete has its own response shape; do not send ordinary command failure text.
            SocketInteractionContext autocompleteContext = new SocketInteractionContext(discordClient, interaction);
            IResult autocompleteResult = await interactionService.ExecuteCommandAsync(autocompleteContext, services);

            if (!autocompleteResult.IsSuccess)
                _logger.Warning("Autocomplete failed: {Reason}", autocompleteResult.ErrorReason);

            return;
        }

        if (interaction.Type is not (InteractionType.ApplicationCommand or InteractionType.ModalSubmit or InteractionType.MessageComponent))
            return;

        IInteractionContext context = new SocketInteractionContext(discordClient, interaction);
        InteractionDiagnostics.CommandUsageDetails usage = InteractionDiagnostics.GetCommandUsageDetails(interaction);

        using InteractionLogScope scope = InteractionLogScope.Begin(
            diagnostics.CreateInteractionLogScopeDetails(interaction, context, usage));

        InteractionDiagnostics.LogCommandUsage(diagnostics.CreateInteractionDiagnosticsLogger(context), context, usage);
        await HandleInteractionAsync(context);
    }

    private async Task HandleInteractionAsync(IInteractionContext context)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        _interactionStopwatches[context.Interaction.Id] = stopwatch;

        try
        {
            IResult result = await interactionService.ExecuteCommandAsync(context, services);

            diagnostics
                .CreateInteractionDiagnosticsLogger(context)
                .ForContext("event_kind", "interaction.dispatch_completed")
                .Debug("Interaction dispatched in {DispatchMs} ms", stopwatch.Elapsed.TotalMilliseconds);

            if (!result.IsSuccess)
                await CompleteInteractionAsync(command: null, context, result);
        }
        catch (Exception ex)
        {
            await CompleteInteractionAsync(command: null, context, ExecuteResult.FromError(ex));
        }
    }

    private Task HandleInteractionExecutedAsync(ICommandInfo? command, IInteractionContext context, IResult result) =>
        CompleteInteractionAsync(command, context, result);

    private async Task CompleteInteractionAsync(ICommandInfo? command, IInteractionContext context, IResult result)
    {
        if (!_interactionStopwatches.TryRemove(context.Interaction.Id, out Stopwatch? stopwatch))
            return;

        ILogger interactionLogger = _logger;
        bool redact = InteractionDiagnostics.IsCrabInteraction(context.Interaction);

        try
        {
            interactionLogger = diagnostics
                .CreateInteractionDiagnosticsLogger(context)
                .ForContext("event_kind", "interaction.execution_completed")
                .ForContext("command_module", command?.Module.Name)
                .ForContext("command_group", command?.Module.SlashGroupName)
                .ForContext("command_name", command?.Name)
                .ForContext("user_id", context.User.Id)
                .ForContext("guild_id", context.Guild?.Id)
                .ForContext("channel_id", context.Channel?.Id)
                .ForContext("end_to_end_ms", (DateTimeOffset.UtcNow - context.Interaction.CreatedAt).TotalMilliseconds)
                .ForContext("total_ms", Math.Round(stopwatch.Elapsed.TotalMilliseconds, digits: 2));

            if (result.IsSuccess)
            {
                interactionLogger.Debug("Interaction completed in {TotalMs} ms", stopwatch.Elapsed.TotalMilliseconds);

                return;
            }

            string message = InteractionFailureResponder.DescribeFailure(result, interactionLogger, redact);

            await InteractionFailureResponder.RespondToFailureAsync(context.Interaction, message);
        }
        catch (Exception ex)
        {
            ILogger failed = interactionLogger.ForContext("event_kind", "interaction.response_failed");

            if (redact)
                failed.Warning("Failed to respond to a crab interaction ({FailureType})", ex.GetType().Name);
            else
                failed.Warning(ex, "Failed to complete interaction error handling");
        }
    }
}