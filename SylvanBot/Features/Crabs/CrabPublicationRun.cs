using System.Diagnostics;
using System.Net;
using Discord.Net;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabPublication;
using static SylvanBot.Features.Crabs.CrabBoardMessage;

namespace SylvanBot.Features.Crabs;

// One pass for one guild. Only identifiers survive the pass, never the roster or rendered copy.
internal sealed partial class CrabPublicationRun(
    DiscordSocketClient client,
    CrabGame game,
    CrabRecords records,
    CrabIcons icons,
    TimeProvider clock,
    ILogger logger,
    CrabSettings settings,
    CancellationToken ct)
{
    private readonly RequestOptions _request = new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit };
    private readonly Func<string, string> _icon = icons.Snapshot();
    private readonly ulong _destination = settings.BoardChannelId!.Value;
    private readonly ulong _bot = client.CurrentUser.Id;
    private CrabPublication _state = Read(settings.Publication);
    private ILogger? _operation;

    private ulong Guild => settings.GuildId;

    internal ILogger Diagnostics => _operation ?? logger;

    internal async Task PublishAsync(HashSet<ulong> deferredCleanup)
    {
        if (_state.Sending is { } pending)
            await RecoverAsync(pending);

        ITextChannel channel = await ChannelAsync(_destination);
        CrabBoards boards = await records.BoardsAsync(Guild, ct);
        CrabBoardMessage register = new CrabBoardMessage(CrabBoardText.Register(boards.Players));
        CrabBoardMessage office = new CrabBoardMessage(CrabBoardText.Office(boards.Command, _icon));
        CrabBoardMessage list = new CrabBoardMessage(CrabBoardText.NavyList(boards.Seniority, _icon));

        var first = await MaintainAsync(channel, Slot.Register, register, 0);
        var second = await MaintainAsync(channel, Slot.Office, office, first);
        var third = await MaintainAsync(channel, Slot.Navy, list, second);
        if (_state.Current is { } current)
            await MaintainAsync(channel, Slot.Gazette, await GazetteAsync(current), third);

        if (_state.Sending is not null)
            throw new InvalidDataException("Unresolved Discord delivery.");

        await CleanAsync(deferredCleanup);
        while (_state.Next(settings, clock.GetUtcNow()).TryGet(out GazetteIssue? issue))
        {
            CrabBoardMessage paper = await GazetteAsync(issue);
            await CreateAsync(channel, Slot.Gazette, paper, third);
            await CleanAsync(deferredCleanup);
        }
    }

    private async Task<CrabBoardMessage> GazetteAsync(GazetteIssue issue)
    {
        GazetteDay[] days = await records.ProceedingsAsync(Guild, issue, ct);
        var numbers = days
            .SelectMany(day => day.ServiceNumbers())
            .Distinct()
            .ToArray();
        var live = await records.OfficersAsync(Guild, numbers, ct);
        GazetteText paper = GazetteText.Render(issue, days, live, _icon);
        return new CrabBoardMessage(paper.Text, issue, paper.Supplement);
    }

    private async Task<ulong> MaintainAsync(ITextChannel channel, Slot slot, CrabBoardMessage desired, ulong prefix)
    {
        Post? post = _state.Find(slot);
        if (post is null || !post.Follows(channel.Id, prefix))
            return await CreateAsync(channel, slot, desired, prefix);

        IUserMessage? message = await ReadAsync(channel, post.Id, post.Identity);
        if (message is null)
            return await CreateAsync(channel, slot, desired, prefix);

        Proof proof = desired.Proof;
        var knownFile = !proof.HasFile || (post.Identity.Proof == proof && post.Attachment == message.Attachments.FirstOrDefault()?.Id);
        if (!knownFile || !Matches(message, proof, desired.Issue))
            await EditAsync(message, post, desired, proof);
        else if (post.Identity.Proof != proof)
            await SaveAsync(_state.Updated(post, proof, null));

        return message.Id;
    }

    private async Task EditAsync(IUserMessage message, Post post, CrabBoardMessage desired, Proof proof)
    {
        CheckSize(proof);
        using ActivityLog log = BeginLog("edit", post.Identity);
        await desired.EditAsync(message, post.Identity.Component, _request);
        IUserMessage? edited = await ReadAsync((ITextChannel)message.Channel, post.Id, post.Identity);
        if (edited is null || !Matches(edited, proof, desired.Issue))
            throw new InvalidDataException("Could not verify edited board.");

        var attachment = edited.Attachments.FirstOrDefault()?.Id;
        if (attachment.HasValue && attachment == post.Attachment && !string.Equals(post.Identity.Proof.FileHash, proof.FileHash, StringComparison.Ordinal))
            throw new InvalidDataException("The supplement was not replaced.");

        await SaveAsync(_state.Updated(post, proof, attachment));
        log.Outcome = "verified";
    }

    private async Task<ulong> CreateAsync(ITextChannel channel, Slot slot, CrabBoardMessage desired, ulong prefix)
    {
        if (_state.Sending is not null)
            throw new InvalidDataException("Another create is still unresolved.");

        var operation = _state.Find(slot) is { } previous && previous.Identity.Issue == desired.Issue ? "repair" : "create";
        Attempt attempt = new Attempt(channel.Id, slot, Random.Shared.Next(1, int.MaxValue), prefix, desired.Issue, desired.Proof);
        using ActivityLog log = BeginLog(operation, attempt);
        CheckSize(attempt.Proof);
        MessageComponent components = desired.Components(attempt.Component);
        await SaveAsync(_state.Begin(attempt));
        IUserMessage sent;
        log.Outcome = "uncertain";
        try
        {
            sent = await desired.SendAsync(channel, components, _request);
        }
        catch (HttpException error) when (Rejected(error.HttpCode))
        {
            log.Outcome = "rejected";
            await SaveAsync(new Rejection());
            throw;
        }

        if (!Owned(sent, Guild, channel.Id, _bot) || !Identifies(sent, attempt))
            throw new InvalidDataException("Could not verify the created post.");

        await ConfirmAsync(sent, attempt);
        log.Outcome = "verified";
        return sent.Id;
    }

    private static bool Rejected(HttpStatusCode code) =>
        code is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.NotFound or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.TooManyRequests;

    private void CheckSize(Proof proof)
    {
        if (proof.HasFile && (ulong)proof.Bytes > client.GetGuild(Guild).MaxUploadLimit)
            throw new InvalidDataException("Supplement exceeds the guild upload limit.");
    }

    private async Task RecoverAsync(Attempt attempt)
    {
        using ActivityLog log = BeginLog("reconcile", attempt);
        log.Outcome = "uncertain";
        ITextChannel channel = await ChannelAsync(attempt.Channel);
        IEnumerable<IMessage> recent = await channel.GetMessagesAsync(limit: 100, options: _request)
            .FlattenAsync();
        var candidates = recent
            .Where(message => Owned(message, Guild, channel.Id, _bot) && Identifies(message, attempt))
            .Where(message => SameText(message, attempt.Proof))
            .Where(message => message.Id != settings.MessageId && _state.Candidate(channel.Id, message.Id, attempt.Component))
            .Take(2)
            .ToArray();
        if (candidates.Length != 1)
            return;

        await ConfirmAsync(candidates[0], attempt);
        log.Outcome = "recovered";
    }

    private async Task ConfirmAsync(IMessage message, Attempt attempt)
    {
        var complete = Matches(message, attempt.Proof, attempt.Issue);
        var attachment = message.Attachments.FirstOrDefault()?.Id;
        await SaveAsync(new Receipt(message.Id, attachment, complete));
        if (!complete)
            throw new InvalidDataException("Incomplete publication.");
    }

    private async Task SaveAsync(Update update, bool legacyRemoved = false) =>
        _state = await game.CheckpointAsync(settings, update, ct, legacyRemoved);

    private async Task<ITextChannel> ChannelAsync(ulong id)
    {
        if (await client.Rest.GetChannelAsync(id, _request) is ITextChannel channel && channel.Id == id
            && channel.GuildId == Guild && channel.GetChannelType() == ChannelType.Text)
            return channel;

        throw new UnauthorizedAccessException("Cannot verify the crab channel.");
    }

    private async Task<IUserMessage?> ReadAsync(ITextChannel channel, ulong id, Attempt? identity)
    {
        IMessage? message;
        try
        {
            message = await channel.GetMessageAsync(id, options: _request);
        }
        catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.UnknownMessage)
        {
            return null;
        }

        if (message is null)
            return null;

        if (message.Id != id || !Owned(message, Guild, channel.Id, _bot))
            throw new UnauthorizedAccessException("Crab post ownership mismatch.");

        var purpose = identity is null
            ? message.Content.StartsWith("### 🦀 Crab Leaderboard\n", StringComparison.Ordinal)
            : Identifies(message, identity);
        if (!purpose)
            throw new UnauthorizedAccessException("Crab post purpose mismatch.");

        return (IUserMessage)message;
    }

    private ActivityLog BeginLog(string operation, Attempt? attempt)
    {
        _operation = logger
            .ForContext("event_kind", "crab.publication")
            .ForContext("Operation", operation)
            .ForContext("Slot", attempt?.Slot.ToString() ?? "Legacy")
            .ForContext("Issue", attempt?.Issue?.Number)
            .ForContext("From", attempt?.Issue?.From)
            .ForContext("Through", attempt?.Issue?.Through);
        Diagnostics.Information("Crab publication attempt");
        return new ActivityLog(Diagnostics);
    }

    private sealed class ActivityLog(ILogger log) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();

        internal string Outcome { get; set; } = "failed";

        public void Dispose() => log.Information("Crab publication {Outcome} in {ElapsedMs} ms", Outcome, Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
    }
}
