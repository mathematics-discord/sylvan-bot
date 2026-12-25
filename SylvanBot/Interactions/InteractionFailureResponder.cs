using Discord.Net;

namespace SylvanBot.Interactions;

internal static class InteractionFailureResponder
{
    private const string GenericFailureMessage = "An error occurred while processing that command.";

    public static async Task RespondToFailureAsync(IDiscordInteraction interaction, string message)
    {
        if (!interaction.HasResponded)
        {
            await interaction.RespondAsync(message, ephemeral: true, allowedMentions: AllowedMentions.None);
            return;
        }

        IUserMessage original;

        try
        {
            original = await interaction.GetOriginalResponseAsync();
        }
        catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.UnknownMessage)
        {
            await interaction.FollowupAsync(message, ephemeral: true, allowedMentions: AllowedMentions.None);
            return;
        }

        ulong? sourceId = interaction switch
        {
            IComponentInteraction component => component.Message?.Id,
            IModalInteraction modal => modal.Message?.Id,
            _ => null,
        };

        bool requiresOwnershipCheck = interaction is IComponentInteraction or IModalInteraction;
        bool owned = !requiresOwnershipCheck || (sourceId.HasValue && sourceId.Value != original.Id);
        MessageFlags flags = original.Flags ?? MessageFlags.None;
        bool ephemeral = flags.HasFlag(MessageFlags.Ephemeral);
        bool loading = flags.HasFlag(MessageFlags.Loading);

        bool plainText =
            !flags.HasFlag(MessageFlags.ComponentsV2)
            && original.Components.Count == 0
            && original.Embeds.Count == 0
            && original.Attachments.Count == 0;

        bool canEdit = owned && (loading || (ephemeral && plainText));

        if (canEdit)
        {
            string content = ephemeral ? message : GenericFailureMessage;

            await interaction.ModifyOriginalResponseAsync(properties =>
            {
                properties.Content = content;
                properties.AllowedMentions = AllowedMentions.None;
            });

            return;
        }

        await interaction.FollowupAsync(message, ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    /// <summary>Chooses a safe private error and records the corresponding diagnostic.</summary>
    /// <param name="result">Interaction execution outcome.</param>
    /// <param name="interactionLogger">Logger scoped to the failed command.</param>
    /// <param name="redact">Suppress exception details for sensitive interactions such as naming submissions.</param>
    /// <returns>Caller-facing reason or a generic failure when details must stay private.</returns>
    public static string DescribeFailure(IResult result, ILogger interactionLogger, bool redact = false)
    {
        Exception? exception = result is ExecuteResult execution ? execution.Exception : null;

        // The SDK's generated module callback wraps command faults once before reporting completion.
        if (exception is InteractionException { InnerException: not null } sdkException)
            exception = sdkException.InnerException;

        string message;

        switch (exception)
        {
            case BotCommandException { InnerException: null } refusal:
                message = refusal.Message;
                interactionLogger.Information("Command refused: {Reason}", message);
                break;
            case OperationCanceledException:
                message = "Command processing was cancelled.";
                interactionLogger.Information("Command processing was cancelled");

                break;
            case not null when redact:
                message = GenericFailureMessage;
                interactionLogger.Error("Crab interaction failed ({FailureType})", exception.GetType().Name);
                break;
            case BotCommandException refusal:
                message = refusal.Message;
                interactionLogger.Warning(refusal, "Command operation failed");
                break;
            case not null:
                message = GenericFailureMessage;
                interactionLogger.Error(exception, "Unexpected command failure");

                break;
            default:
                message = result.Error switch
                {
                    InteractionCommandError.UnmetPrecondition => string.IsNullOrWhiteSpace(result.ErrorReason)
                        ? "Command precondition failed."
                        : $"Command failed: {result.ErrorReason}",
                    InteractionCommandError.UnknownCommand => "That command is unavailable.",
                    InteractionCommandError.BadArgs or InteractionCommandError.ParseFailed or InteractionCommandError.ConvertFailed =>
                        "The command arguments could not be understood.",
                    _ => GenericFailureMessage,
                };

                interactionLogger.Information("Command failed: {CommandError}", result.Error);

                break;
        }

        return message;
    }
}