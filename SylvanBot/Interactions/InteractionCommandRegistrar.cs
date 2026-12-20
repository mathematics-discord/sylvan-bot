using SylvanBot.Features.Crabs;
using SylvanBot.Features.Hello;

namespace SylvanBot.Interactions;

/// <summary>Discovers interaction modules and refreshes application artwork after guild registration.</summary>
/// <param name="discordClient">Supplies the connected guilds.</param>
/// <param name="interactionService">Loads and registers application commands.</param>
/// <param name="services">Resolves module dependencies.</param>
/// <param name="icons">Refreshes Navy artwork independently of registration success.</param>
/// <param name="logger">Reports command metadata and registration failures.</param>
public sealed class InteractionCommandRegistrar(
    DiscordSocketClient discordClient,
    InteractionService interactionService,
    IServiceProvider services,
    CrabIcons icons,
    ILogger logger
)
{
    private readonly ILogger _logger = logger.ForContext<InteractionCommandRegistrar>();

    public async Task LoadModulesAsync()
    {
        await interactionService.AddModulesAsync(typeof(HelloModule).Assembly, services);
        _logger.Information("Registered {InteractionModuleCount} interaction modules", interactionService.Modules.Count);
        LogRegisteredInteractionCommands();
    }

    /// <summary>Registers commands for connected guilds, then refreshes shared Navy artwork once.</summary>
    public async Task RegisterCommandsAsync()
    {
        _logger.Information("Registering application commands in {GuildCount} guilds", discordClient.Guilds.Count);

        foreach (SocketGuild guild in discordClient.Guilds)
            await RegisterGuildAsync(guild);

        await icons.RefreshAsync();
    }

    /// <summary>Registers commands for a newly joined guild and refreshes Navy artwork.</summary>
    /// <param name="guild">Guild receiving the current command set.</param>
    public async Task RegisterCommandsToGuildAsync(SocketGuild guild)
    {
        await RegisterGuildAsync(guild);
        await icons.RefreshAsync();
    }

    private async Task RegisterGuildAsync(SocketGuild guild)
    {
        try
        {
            await interactionService.RegisterCommandsToGuildAsync(guild.Id, deleteMissing: true);
            _logger.Information("Application commands registered to guild {GuildId}", guild.Id);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to register application commands to guild {GuildId}", guild.Id);
        }
    }

    private static IEnumerable<ModuleInfo> EnumerateModules(IEnumerable<ModuleInfo> modules)
    {
        foreach (ModuleInfo module in modules)
        {
            yield return module;

            foreach (ModuleInfo subModule in EnumerateModules(module.SubModules))
                yield return subModule;
        }
    }

    private static IReadOnlyCollection<object> DescribeCommands(IEnumerable<ModuleInfo> modules)
    {
        List<object> commands = [];

        foreach (ModuleInfo module in modules)
        {
            commands.AddRange(
                module.SlashCommands
                    .Select(command =>
                        DescribeCommand(
                            "Slash",
                            module,
                            command,
                            module.SlashGroupName,
                            wildcards: null,
                            modalType: null)));

            commands.AddRange(
                module.ContextCommands
                    .Select(command =>
                        DescribeCommand("Context", module, command, slashGroup: null, wildcards: null, modalType: null)));

            commands.AddRange(
                module.ComponentCommands
                    .Select(command =>
                        DescribeCommand(
                            "Component",
                            module,
                            command,
                            slashGroup: null,
                            command.SupportsWildCards,
                            modalType: null)));

            commands.AddRange(
                module.ModalCommands
                    .Select(command =>
                        DescribeCommand(
                            "Modal",
                            module,
                            command,
                            slashGroup: null,
                            command.SupportsWildCards,
                            command.Modal.Type.FullName)));
        }

        return commands;
    }

    private static object DescribeCommand(
        string type,
        ModuleInfo module,
        ICommandInfo command,
        string? slashGroup,
        bool? wildcards,
        string? modalType
    ) =>
        new
        {
            Type = type,
            Module = module.Name,
            SlashGroup = slashGroup,
            command.Name,
            Method = command.MethodName,
            SupportsWildCards = wildcards,
            ModalType = modalType,
        };

    private void LogRegisteredInteractionCommands()
    {
        ModuleInfo[] modules = EnumerateModules(interactionService.Modules)
            .ToArray();

        var moduleDetails = modules
            .Select(module => new
            {
                module.Name,
                module.SlashGroupName,
                SlashCommandCount = module.SlashCommands.Count,
                ContextCommandCount = module.ContextCommands.Count,
                ComponentCommandCount = module.ComponentCommands.Count,
                ModalCommandCount = module.ModalCommands.Count,
            })
            .ToArray();

        IReadOnlyCollection<object> commandDetails = DescribeCommands(modules);

        _logger.Information(
            "Registered interaction commands. SlashCommandCount={SlashCommandCount} ContextCommandCount={ContextCommandCount} ComponentCommandCount={ComponentCommandCount} ModalCommandCount={ModalCommandCount} ModuleCount={ModuleCount}",
            interactionService.SlashCommands.Count,
            interactionService.ContextCommands.Count,
            interactionService.ComponentCommands.Count,
            interactionService.ModalCommands.Count,
            moduleDetails.Length);

        _logger.Information(
            "Registered interaction command details. Modules={@InteractionModules} Commands={@InteractionCommands}",
            moduleDetails,
            commandDetails);
    }
}