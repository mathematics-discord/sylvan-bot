namespace SylvanBot.Interactions;

public sealed class InteractionDiagnostics(ILogger logger)
{
    private const string DiagEventName = "interaction_diagnostics";
    private readonly ILogger _logger = logger.ForContext<DiscordInteractionHandler>();
    private readonly string _serviceInstanceId = Environment.MachineName;

    internal static bool IsCrabInteraction(IDiscordInteraction interaction) => interaction switch
    {
        SocketSlashCommand slash => slash.Data.Name is "crab" or "crab2" || GetSlashCommandName(slash) is "mod crab2" or "config crabs2",
        SocketMessageComponent component => component.Data.CustomId.StartsWith("cr3:", StringComparison.Ordinal),
        SocketModal modal => modal.Data.CustomId.StartsWith("cr3:", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Identifies command usage while withholding private Navy query targets and opaque component IDs.</summary>
    /// <param name="interaction">Incoming gateway interaction.</param>
    /// <returns>Command identity and permitted target metadata.</returns>
    public static CommandUsageDetails GetCommandUsageDetails(SocketInteraction interaction)
    {
        return interaction switch
        {
            SocketSlashCommand slashCommand => GetSlashUsageDetails(slashCommand),
            SocketUserCommand userCommand => GetUserContextUsageDetails(userCommand),
            SocketMessageCommand messageCommand => GetMessageContextUsageDetails(messageCommand),
            _ => new CommandUsageDetails(GetInteractionName(interaction), InvokeeUserId: null, InvokeeUsername: null, InvokeeSource: null),
        };
    }

    public static void LogCommandUsage(ILogger interactionLogger, IInteractionContext context, CommandUsageDetails usage)
    {
        interactionLogger
            .ForContext("method_context", $"{nameof(DiscordInteractionHandler)}.{nameof(LogCommandUsage)}")
            .ForContext("event_kind", "interaction.command_invoked")
            .ForContext("component", "interaction_dispatch")
            .ForContext("outcome", "received")
            .ForContext("gateway_delay_ms", (DateTimeOffset.UtcNow - context.Interaction.CreatedAt).TotalMilliseconds)
            .ForContext("command_name", usage.CommandName)
            .ForContext("invoker_user_id", context.User.Id)
            .ForContext("invokee_user_id", usage.InvokeeUserId)
            .ForContext("invokee_username", usage.InvokeeUsername)
            .ForContext("invokee_source", usage.InvokeeSource)
            .Debug("Command invoked");
    }

    public ILogger CreateInteractionDiagnosticsLogger(IInteractionContext context)
    {
        ILogger interactionLogger = _logger
            .ForContext("diag_event", DiagEventName)
            .ForContext("service_instance_id", _serviceInstanceId)
            .ForContext("process_id", Environment.ProcessId)
            .ForContext("interaction_id", context.Interaction.Id)
            .ForContext("interaction_type", context.Interaction.Type.ToString());

        return context.Interaction is SocketInteraction socketInteraction
            ? interactionLogger
                .ForContext("interaction_name", GetInteractionName(socketInteraction))
                .ForContext("interaction_created_at_utc", socketInteraction.CreatedAt.UtcDateTime.ToString("O"))
            : interactionLogger;
    }

    public InteractionLogScopeDetails CreateInteractionLogScopeDetails(
        SocketInteraction interaction,
        IInteractionContext context,
        CommandUsageDetails usage
    ) =>
        new InteractionLogScopeDetails(
            _serviceInstanceId,
            Environment.ProcessId,
            interaction.Id,
            interaction.Type.ToString(),
            GetInteractionName(interaction),
            interaction.CreatedAt.UtcDateTime.ToString("O"),
            context.User.Id,
            context.Guild?.Id,
            context.Channel?.Id,
            interaction.Type == InteractionType.ApplicationCommand ? usage.CommandName : null);

    private static IEnumerable<SocketSlashCommandDataOption> EnumerateSlashOptions(IReadOnlyCollection<SocketSlashCommandDataOption> options)
    {
        foreach (SocketSlashCommandDataOption option in options)
        {
            yield return option;

            foreach (SocketSlashCommandDataOption nested in EnumerateSlashOptions(option.Options))
                yield return nested;
        }
    }

    private static string GetInteractionName(SocketInteraction interaction)
    {
        return interaction switch
        {
            SocketSlashCommand slashCommand => GetSlashCommandName(slashCommand),
            SocketUserCommand userCommand => userCommand.Data.Name,
            SocketMessageCommand messageCommand => messageCommand.Data.Name,
            // Poll routes contain the choice. Never log it alongside the voter.
            SocketMessageComponent component when component.Data.CustomId.StartsWith("poll:", StringComparison.Ordinal) => "poll",
            SocketModal modal when modal.Data.CustomId.StartsWith("poll:", StringComparison.Ordinal) => "poll",
            _ when IsCrabInteraction(interaction) => "crab",
            SocketMessageComponent component => component.Data.CustomId,
            SocketModal modal => modal.Data.CustomId,
            _ => interaction.Type.ToString(),
        };
    }

    private static CommandUsageDetails GetMessageContextUsageDetails(SocketMessageCommand messageCommand)
    {
        IUser? invokee = messageCommand.Data.Message.Author;

        return new CommandUsageDetails(
            messageCommand.Data.Name,
            invokee?.Id,
            invokee?.Username,
            "message_context_author");
    }

    private static string GetSlashCommandName(SocketSlashCommand command)
    {
        List<string> parts = [command.Data.Name];
        IReadOnlyCollection<SocketSlashCommandDataOption> options = command.Data.Options;

        while (true)
        {
            SocketSlashCommandDataOption? subCommandOption = options.FirstOrDefault(option =>
                option.Type is ApplicationCommandOptionType.SubCommand
                    or ApplicationCommandOptionType.SubCommandGroup);

            if (subCommandOption is null)
                return string.Join(" ", parts);

            parts.Add(subCommandOption.Name);
            options = subCommandOption.Options;
        }
    }

    private static CommandUsageDetails GetSlashUsageDetails(SocketSlashCommand slashCommand)
    {
        var commandName = GetSlashCommandName(slashCommand);

        if (string.Equals(slashCommand.Data.Name, "crab", StringComparison.Ordinal))
            return new CommandUsageDetails(commandName, InvokeeUserId: null, InvokeeUsername: null, InvokeeSource: null);

        IEnumerable<SocketSlashCommandDataOption> options = EnumerateSlashOptions(slashCommand.Data.Options);

        foreach (SocketSlashCommandDataOption option in options)
        {
            if (option.Type is not (ApplicationCommandOptionType.User or ApplicationCommandOptionType.Mentionable))
                continue;

            switch (option.Value)
            {
                case SocketGuildUser guildUser:
                    return new CommandUsageDetails(
                        commandName,
                        guildUser.Id,
                        guildUser.Username,
                        $"slash_option:{option.Name}");
                case SocketUser socketUser:
                    return new CommandUsageDetails(
                        commandName,
                        socketUser.Id,
                        socketUser.Username,
                        $"slash_option:{option.Name}");
                case IUser user:
                    return new CommandUsageDetails(
                        commandName,
                        user.Id,
                        user.Username,
                        $"slash_option:{option.Name}");
                case ulong userId:
                    return new CommandUsageDetails(
                        commandName,
                        userId,
                        InvokeeUsername: null,
                        $"slash_option:{option.Name}");
            }
        }

        return new CommandUsageDetails(commandName, InvokeeUserId: null, InvokeeUsername: null, InvokeeSource: null);
    }

    private static CommandUsageDetails GetUserContextUsageDetails(SocketUserCommand userCommand)
    {
        IUser? invokee = userCommand.Data.Member ?? ((IUserCommandInteractionData)userCommand.Data).User;

        return new CommandUsageDetails(
            userCommand.Data.Name,
            invokee?.Id,
            invokee?.Username,
            "user_context_target");
    }

    public readonly record struct CommandUsageDetails(string CommandName, ulong? InvokeeUserId, string? InvokeeUsername, string? InvokeeSource);
}