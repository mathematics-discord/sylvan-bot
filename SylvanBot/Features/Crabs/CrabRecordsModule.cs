using SylvanBot.Application.Features.Crabs;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Crabs;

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

    [SlashCommand("inspect", "Read an officer’s current service record")]
    public async Task InspectAsync([Summary("service_number")] [MinValue(1)] [MaxValue(5000)] int number)
    {
        await DeferAsync(ephemeral: true);
        var service = await records.InspectAsync(Context.Guild.Id, number, Stopping);
        await ReplyAsync(service.HasValue ? CrabPages.Inspect(service.Value, icons.Get) : Empty);
    }

    [SlashCommand("named", "List the officers currently named by a member")]
    public async Task NamedAsync(IUser? user = null)
    {
        await DeferAsync(ephemeral: true);
        var userId = user?.Id ?? Context.User.Id;
        RankedCrab[] named = await records.NamedAsync(Context.Guild.Id, userId, Stopping);
        var names = named
            .Select(row => $"{icons.Get(row.Rank.SleeveKey)} {CrabPresentation.Identity(row)}");
        var text = named.Length == 0 ? "No current names." : string.Join('\n', names);
        await ReplyAsync($"### Named by <@{userId}>\n{text}");
    }

    [SlashCommand("statistics", "See the Navy’s service totals")]
    public async Task StatisticsAsync()
    {
        await DeferAsync(ephemeral: true);
        var totals = await records.StatisticsAsync(Context.Guild.Id, Stopping);
        if (!totals.TryGet(out CrabRecords.Statistics? stats))
        {
            await ReplyAsync(Empty);
            return;
        }

        await ReplyAsync($"### Navy statistics\nPopulation · {stats.Population}\nNamed · {stats.Named}/{stats.Population}\n"
            + $"Inspections · {stats.Inspections}\nExpeditions · {stats.Expeditions}\nGrand Fleets · {stats.Fleet}\nGrand Armadas · {stats.Armada}\n"
            + $"Successions · {stats.Successions}\nDistinct holders of supreme command · {stats.Holders}");
    }

    [SlashCommand("history", "Read the history of supreme command")]
    public async Task HistoryAsync()
    {
        await DeferAsync(ephemeral: true);
        DateTimeOffset now = clock.GetUtcNow();
        CrabRecords.History history = await records.HistoryAsync(Context.Guild.Id, 0, 0, Stopping);
        if (history.Latest == 0)
        {
            await ReplyAsync(Empty);
            return;
        }

        CrabControls.View view = new CrabControls.View(Context.Guild.Id, Context.Channel.Id, Context.User.Id, now.AddMinutes(15), history.Latest, null);
        var text = CrabPages.History(history, 0, now, icons.Get);
        await OpenAsync(view, text);
    }

    [ComponentInteraction("cr3:open:*", true)]
    public async Task ManifestAsync(string token)
    {
        SocketMessageComponent click = (SocketMessageComponent)Context.Interaction;
        await click.DeferLoadingAsync(ephemeral: true);
        try
        {
            CrabManifest manifest = await controls.ReadManifestAsync(token, Context.Guild.Id, Context.Channel.Id);
            CrabControls.View view = new CrabControls.View(
                Context.Guild.Id, Context.Channel.Id, Context.User.Id, manifest.ExpiresUtc, manifest.Rows.Length, token);
            await OpenAsync(view, await ManifestTextAsync(manifest, 0));
            logger.Information("Crab manifest {CallId} opened in guild {GuildId}", manifest.CallId, manifest.GuildId);
        }
        catch (Exception ex)
        {
            await ReplyAsync(Failure(ex));
        }
    }

    [ComponentInteraction("cr3:turn:*:*:*:*", true)]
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
        var live = await records.OfficersAsync(Context.Guild.Id, numbers, Stopping);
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

        await ShowAsync(CrabPages.Build(text, 0, view, token));
    }

    private Task ShowAsync(MessageComponent components) => ModifyOriginalResponseAsync(message =>
    {
        message.Components = components;
        message.Flags = MessageFlags.ComponentsV2;
        message.AllowedMentions = AllowedMentions.None;
    });

    private Task ReplyAsync(string text) => ShowAsync(new ComponentBuilderV2().WithTextDisplay(text).Build());

    private string Failure(Exception ex)
    {
        if (ex is BotCommandException expected)
            logger.Information("Crab view declined {Reason}", expected.Message);
        else
            logger.Warning("Crab view unavailable ({FailureType})", ex.GetType().Name);
        return ex is BotCommandException refusal ? refusal.Message : CrabControls.Unavailable;
    }
}
