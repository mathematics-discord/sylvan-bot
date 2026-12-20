using SylvanBot.Application.Features.Crabs;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Crabs;

/// <summary>Guild commands and private page controls for service records and expedition manifests.</summary>
/// <param name="records">Reads guild-scoped records and live name revisions.</param>
/// <param name="controls">Authenticates dispatch references and viewer-bound sessions.</param>
/// <param name="icons">Resolves application emoji, with an empty string for missing artwork.</param>
/// <param name="clock">Dates open terms and history sessions.</param>
/// <param name="lifetime">Signals shutdown to outstanding requests.</param>
/// <param name="logger">Records page outcomes without disclosing private targets.</param>
[Group("crab", "Read the Navy’s service records")]
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public sealed class CrabRecordsModule(
    CrabRecords records,
    CrabControls controls,
    CrabIcons icons,
    TimeProvider clock,
    IHostApplicationLifetime lifetime,
    ILogger logger) : SlashCommandBase
{
    private const string Empty = "This server has no commissioned Navy yet.";
    private CancellationToken Stopping => lifetime.ApplicationStopping;

    /// <summary>Shows one officer’s current service and command totals privately.</summary>
    /// <param name="number">Permanent service number from 1 to 5,000.</param>
    [SlashCommand("inspect", "Read an officer’s current service record")]
    public async Task InspectAsync([Summary("service_number")] [MinValue(1)] [MaxValue(5000)] int number)
    {
        await DeferAsync(ephemeral: true);
        DotNext.Optional<CrabRecords.Service> service = await records.InspectAsync(Context.Guild.Id, number, Stopping);
        await ReplyAsync(service.HasValue ? CrabPages.Inspect(service.Value, icons.Get) : Empty);
    }

    /// <summary>Privately lists the officers currently named by a member.</summary>
    /// <param name="user">Member to look up, defaulting to the caller.</param>
    [SlashCommand("named", "List the officers currently named by a member")]
    public async Task NamedAsync(IUser? user = null)
    {
        await DeferAsync(ephemeral: true);
        var userId = user?.Id ?? Context.User.Id;
        RankedCrab[] named = await records.NamedAsync(Context.Guild.Id, userId, Stopping);

        IEnumerable<string> names = named
            .Select(row => $"{icons.Get(row.Rank.SleeveKey)} {CrabPresentation.Identity(row)}");

        var text = named.Length == 0 ? "No current names." : string.Join(separator: '\n', names);
        await ReplyAsync($"### Named by <@{userId}>\n{text}");
    }

    /// <summary>Privately reports the guild’s aggregate service and changes of command.</summary>
    [SlashCommand("statistics", "See the Navy’s service totals")]
    public async Task StatisticsAsync()
    {
        await DeferAsync(ephemeral: true);
        DotNext.Optional<CrabRecords.Statistics> totals = await records.StatisticsAsync(Context.Guild.Id, Stopping);

        if (!totals.TryGet(out CrabRecords.Statistics? stats))
        {
            await ReplyAsync(Empty);
            return;
        }

        await ReplyAsync(
            $"### Navy statistics\nPopulation · {stats.Population}\nNamed · {stats.Named}/{stats.Population}\n"
            + $"Inspections · {stats.Inspections}\nExpeditions · {stats.Expeditions}\nGrand Fleets · {stats.Fleet}\nGrand Armadas · {stats.Armada}\n"
            + $"Successions · {stats.Successions}\nDistinct holders of supreme command · {stats.Holders}");
    }

    /// <summary>Opens a private history view with a fixed appointment cutoff and fifteen-minute controls.</summary>
    [SlashCommand("history", "Read the history of supreme command")]
    public async Task HistoryAsync()
    {
        await DeferAsync(ephemeral: true);
        CrabRecords.History history = await records.HistoryAsync(Context.Guild.Id, latest: 0, page: 0, Stopping);
        DateTimeOffset now = clock.GetUtcNow();

        if (history.LatestAppointment == 0)
        {
            await ReplyAsync(Empty);
            return;
        }

        CrabControls.View view = new CrabControls.View(
            Context.Guild.Id,
            Context.Channel.Id,
            Context.User.Id,
            now.AddMinutes(15),
            history.LatestAppointment,
            Manifest: null);

        var text = CrabPages.History(history, page: 0, now, icons.Get);
        await OpenAsync(view, text);
    }

    /// <summary>Opens a private copy of a dispatch in its original channel.</summary>
    /// <param name="token">Opaque manifest reference on the public report.</param>
    [ComponentInteraction("cr3:open:*", ignoreGroupNames: true)]
    public async Task ManifestAsync(string token)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        await click.DeferLoadingAsync(ephemeral: true);

        try
        {
            CrabManifest manifest = await controls.ReadManifestAsync(token, Context.Guild.Id, Context.Channel.Id);

            CrabControls.View view = new CrabControls.View(
                Context.Guild.Id,
                Context.Channel.Id,
                Context.User.Id,
                manifest.ExpiresUtc,
                manifest.Rows.Length,
                token);

            await OpenAsync(view, await ManifestTextAsync(manifest, page: 0));
            logger.Information("Crab manifest {CallId} opened in guild {GuildId}", manifest.CallId, manifest.GuildId);
        }
        catch (Exception ex)
        {
            await ReplyAsync(Failure(ex));
        }
    }

    /// <summary>Rechecks the viewer, origin, and page before updating an ephemeral record.</summary>
    /// <param name="kind">History or manifest control namespace.</param>
    /// <param name="token">Viewer-bound session reference.</param>
    /// <param name="page">Current zero-based page.</param>
    /// <param name="action">Requested navigation action.</param>
    [ComponentInteraction("cr3:turn:*:*:*:*", ignoreGroupNames: true)]
    public async Task TurnAsync(string kind, string token, int page, string action)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        await click.DeferAsync();

        try
        {
            CrabControls.View view = await controls.ReadViewAsync(kind, token, Context.Guild.Id, Context.Channel.Id, Context.User.Id, page);

            if (click.Message.Flags?.HasFlag(MessageFlags.Ephemeral) != true)
                throw new BotCommandException("That page is not available.");

            page = view.Turn(page, action);
            string text;

            if (view.Manifest is { } reference)
            {
                CrabManifest manifest = await controls.ReadManifestAsync(reference, Context.Guild.Id, Context.Channel.Id);
                text = await ManifestTextAsync(manifest, page);
            }
            else
            {
                CrabRecords.History history = await records.HistoryAsync(Context.Guild.Id, view.Count, page, Stopping);
                text = CrabPages.History(history, page, clock.GetUtcNow(), icons.Get);
            }

            await ShowAsync(CrabPages.Build(text, page, view, token));
            logger.Information("Crab {View} page {Page} viewed", kind, page + 1);
        }
        catch (Exception ex)
        {
            await FollowupAsync(Failure(ex), ephemeral: true, allowedMentions: AllowedMentions.None);
        }
    }

    private async Task<string> ManifestTextAsync(CrabManifest manifest, int page)
    {
        var numbers = manifest.Rows
            .Skip(page * 20)
            .Take(20)
            .Select(row => row.Number)
            .ToArray();

        IReadOnlyDictionary<int, Crab> live = await records.OfficersAsync(Context.Guild.Id, numbers, Stopping);
        return CrabPages.Manifest(manifest, page, live, icons.Get);
    }

    private async Task OpenAsync(CrabControls.View view, string text)
    {
        string? token = null;

        try
        {
            token = await controls.ViewAsync(view);
        }
        catch (Exception ex)
        {
            logger.Warning("Crab page controls unavailable ({FailureType})", ex.GetType().Name);
            text += "\nPage controls are unavailable.";
        }

        await ShowAsync(CrabPages.Build(text, page: 0, view, token));
    }

    private Task ShowAsync(MessageComponent components) => ModifyOriginalResponseAsync(message =>
    {
        message.Components = components;
        message.Flags = MessageFlags.ComponentsV2;
        message.AllowedMentions = new AllowedMentions { UserIds = [Context.User.Id] };
    });

    private Task ReplyAsync(string text) => ShowAsync(
        new ComponentBuilderV2()
            .WithTextDisplay(text)
            .Build());

    private string Failure(Exception ex)
    {
        if (ex is BotCommandException expected)
            logger.Information(expected, "Crab view declined");
        else
            logger.Warning("Crab view unavailable ({FailureType})", ex.GetType().Name);

        return ex is BotCommandException refusal ? refusal.Message : CrabControls.Unavailable;
    }
}