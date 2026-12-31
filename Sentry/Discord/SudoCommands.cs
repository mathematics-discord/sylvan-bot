using System.Globalization;
using DotNext;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;

namespace Sentry;

internal sealed class SudoCommands(GatewayClient gateway, DiscordRoles roles, Settings settings, Sudo sudo) : BackgroundService
{
    private ulong _commandId;

    internal bool Ready => _commandId != 0 && gateway.Status == WebSocketStatus.Ready;

    private static SlashCommandProperties Definition()
    {
        ApplicationCommandOptionProperties capability = new ApplicationCommandOptionProperties(
            ApplicationCommandOptionType.String, "capability", "Which capability?")
        {
            Required = true,
            Autocomplete = true,
        };
        ApplicationCommandOptionProperties minutes = new ApplicationCommandOptionProperties(
            ApplicationCommandOptionType.Integer, "minutes", "Duration in minutes. Defaults to 60 or the capability limit if lower.")
        {
            MinValue = 1,
        };
        return new SlashCommandProperties("sudo", "Manage your temporary roles")
        {
            Options =
            [
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "activate", "Request a temporary role")
                    { Options = [capability, minutes] },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "end", "Cancel a request or end access")
                    { Options = [capability] },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "status", "Show your requests and access"),
            ],
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        gateway.InteractionCreate += Receive;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                if (_commandId == 0)
                    await RegisterAsync(timeout.Token);

                if (gateway.Status == WebSocketStatus.Disconnected)
                    await gateway.StartAsync(cancellationToken: timeout.Token);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                Console.Error.WriteLine("Sentry Discord verification, registration, or Gateway connection failed. Retrying.");
            }

            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }

    private async Task RegisterAsync(CancellationToken cancellation)
    {
        await roles.VerifyAsync(cancellation);
        GuildApplicationCommand command = await gateway.Rest.CreateGuildApplicationCommandAsync(
            settings.ApplicationId, settings.GuildId, Definition(), cancellationToken: cancellation);
        if (command.ApplicationId != settings.ApplicationId || command.GuildId != settings.GuildId || command.Name != "sudo")
            throw new InvalidDataException("Unexpected command registration.");

        _commandId = command.Id;
    }

    private ValueTask Receive(Interaction interaction)
    {
        if (!OurCommand(interaction) || interaction.User is not GuildInteractionUser member || member.IsBot || member.IsSystemUser == true
            || interaction.Data is not SlashCommandInteractionData { Options: [{ Type: ApplicationCommandOptionType.SubCommand } command] }
            || command.Name is not ("activate" or "end" or "status"))
            return ValueTask.CompletedTask;

        _ = ReplyAsync(interaction, member, command);
        return ValueTask.CompletedTask;
    }

    private bool OurCommand(Interaction interaction) =>
        interaction.ApplicationId == settings.ApplicationId && interaction.GuildId == settings.GuildId
        && interaction.Context == InteractionContextType.Guild && interaction.Data is SlashCommandInteractionData data
        && data.Id == _commandId && data.Name == "sudo";

    private async Task ReplyAsync(Interaction interaction, GuildInteractionUser member, ApplicationCommandInteractionDataOption command)
    {
        try
        {
            if (interaction is AutocompleteInteraction)
            {
                await interaction.SendResponseAsync(InteractionCallback.Autocomplete(Choices(member, command)));
                return;
            }

            await interaction.SendResponseAsync(InteractionCallback.DeferredMessage(MessageFlags.Ephemeral));
            string reply;
            try
            {
                reply = await ExecuteCommandAsync(member.Id, command);
            }
            catch (Exception)
            {
                reply = "Sentry could not finish. Check /sudo status and contact the owner if access remains.";
            }

            await interaction.ModifyResponseAsync(message =>
            {
                message.Content = reply;
                message.AllowedMentions = AllowedMentionsProperties.None;
            });
        }
        catch (Exception)
        {
            Console.Error.WriteLine("A private Discord interaction response failed.");
        }
    }

    private IEnumerable<ApplicationCommandOptionChoiceProperties> Choices(
        GuildInteractionUser member, ApplicationCommandInteractionDataOption command)
    {
        ApplicationCommandInteractionDataOption? option = command.Options?
            .SingleOrDefault(item => item.Focused && item.Name == "capability");
        if (option?.Value == null || command.Name is not ("activate" or "end"))
            return [];

        return sudo.Choices(member.Id, member.RoleIds, command.Name == "end", option.Value)
            .Select(key => new ApplicationCommandOptionChoiceProperties(key, key));
    }

    private async Task<string> ExecuteCommandAsync(ulong userId, ApplicationCommandInteractionDataOption command)
    {
        if (command.Name == "status")
            return Format(sudo.StatusFor(userId));

        string? key = command.Options?
            .SingleOrDefault(item => item.Name == "capability")?.Value;
        if (key == null)
            return "Choose a capability.";

        if (command.Name == "end")
            return await sudo.EndAsync(userId, key) switch
            {
                Access.Pending => "Request cancelled.",
                Access.Inactive => "Inactive.",
                _ => "Removal requested. Check /sudo status until access is inactive.",
            };

        Optional<int> minutes = Optional<int>.None;
        ApplicationCommandInteractionDataOption? duration = command.Options?
            .SingleOrDefault(item => item.Name == "minutes");
        if (duration != null)
        {
            if (!int.TryParse(duration.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
                return "Enter a whole number of minutes within the capability limit.";

            minutes = value;
        }

        Optional<Guid> link = await sudo.RequestAsync(userId, key, minutes);
        return link.HasValue
            ? $"Confirm your request within five minutes. Keep this link private.\n<{settings.Origin}/approve/{link.Value:N}>"
            : "Unavailable. Check your eligibility, duration, and /sudo status. Grants may be disabled.";
    }

    private static string Format(IReadOnlyList<Status> statuses)
    {
        if (statuses.Count == 0)
            return "Inactive. No pending requests or unsettled roles.";

        IEnumerable<string> lines = statuses
            .Select(status => status.Access switch
            {
                Access.Pending => $"{status.Key} — pending",
                Access.Active => $"{status.Key} — active until <t:{status.Until.ToUnixTimeSeconds()}:F>",
                _ => $"{status.Key} — removal unresolved. Contact the owner if access remains.",
            });
        return string.Join('\n', lines);
    }
}