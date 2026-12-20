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

    internal bool Searching => _state.Search is { Finished: false };
    internal ILogger Diagnostics => _operation ?? logger;

    internal async Task PublishAsync(HashSet<ulong> deferredCleanup, bool scoresOnly)
    {
        if (_state.Sending is { } pending)
        {
            await RecoverAsync(pending);

            if (Searching)
                return;

            scoresOnly = false;
        }

        ITextChannel channel = await ChannelAsync(_destination);
        CrabBoards boards = await records.BoardsAsync(Guild, ct);
        CrabBoardMessage register = new CrabBoardMessage(CrabBoardText.Register(boards.Players));
        CrabBoardMessage office = new CrabBoardMessage(CrabBoardText.Office(boards.Command, _icon));
        CrabBoardMessage list = new CrabBoardMessage(CrabBoardText.NavyList(boards.Seniority, _icon));

        // Only a score update can reuse verified, unchanged posts. A repair can displace every later slot.
        var reuse = scoresOnly && _state.BoardsInOrder(_destination) && !_state.Next(settings, clock.GetUtcNow()).HasValue;
        var registerId = await MaintainAsync(channel, Slot.Register, register, prefix: 0, reuse);
        var officeId = await MaintainAsync(channel, Slot.Office, office, registerId, reuse);
        var navyId = await MaintainAsync(channel, Slot.Navy, list, officeId, reuse);

        Post? gazette = _state.Find(Slot.Gazette);

        if (gazette?.Identity.Issue is { } current && (!reuse || !gazette.Follows(_destination, navyId)))
        {
            CrabBoardMessage paper = await GazetteAsync(current);
            await MaintainAsync(channel, Slot.Gazette, paper, navyId, reuse: false);
        }

        await CleanAsync(deferredCleanup);

        while (_state.Next(settings, clock.GetUtcNow()).TryGet(out GazetteIssue? issue))
        {
            CrabBoardMessage paper = await GazetteAsync(issue);
            await CreateAsync(channel, Slot.Gazette, paper, navyId);
            await CleanAsync(deferredCleanup);
        }
    }

    private async Task<CrabBoardMessage> GazetteAsync(GazetteIssue issue)
    {
        GazetteDay[] days = await records.ProceedingsAsync(Guild, issue, ct);
        var firstReservation = issue != _state.Current && issue != _state.Reserved;

        if (firstReservation && Array.Exists(days, day => day.Version == 1))
            await game.FreezeEditorialsAsync(Guild, issue, days, ct);

        var numbers = days
            .SelectMany(day => day.ServiceNumbers())
            .Distinct()
            .ToArray();

        IReadOnlyDictionary<int, Crab> live = await records.OfficersAsync(Guild, numbers, ct);
        GazetteText paper = GazetteText.Render(issue, days, live, _icon);
        return new CrabBoardMessage(paper.Text, issue, paper.Supplement);
    }

    private async Task<ulong> MaintainAsync(ITextChannel channel, Slot slot, CrabBoardMessage desired, ulong prefix, bool reuse)
    {
        Post? post = _state.Find(slot);

        if (post is null || !post.Follows(channel.Id, prefix))
            return await CreateAsync(channel, slot, desired, prefix);

        if (reuse && post.Identity.Proof == desired.Proof)
            return post.Id;

        if (await UpdateIfPresentAsync(channel, post, desired))
            return post.Id;

        return await CreateAsync(channel, slot, desired, prefix);
    }

    private async Task<bool> UpdateIfPresentAsync(ITextChannel channel, Post post, CrabBoardMessage desired)
    {
        IUserMessage? message = await ReadAsync(channel, post.Id, post.Identity);

        if (message is null)
            return false;

        Proof proof = desired.Proof;

        if (!Matches(message, proof, desired.Issue) || !post.VerifiesFile(proof, message.Attachments.FirstOrDefault()?.Id))
            await EditAsync(message, post, desired, proof);
        else if (post.Identity.Proof != proof)
            await SaveAsync(_state.Updated(post, proof, attachment: null));

        return true;
    }

    private async Task EditAsync(IUserMessage message, Post post, CrabBoardMessage desired, Proof proof)
    {
        CheckUpload(proof, "edit");
        using ActivityLog log = BeginLog("edit", post.Identity);
        var priorAttachment = message.Attachments.FirstOrDefault()?.Id;
        await desired.EditAsync(message, post.Identity.Component, _request);
        IUserMessage? edited = await ReadAsync((ITextChannel)message.Channel, post.Id, post.Identity);

        if (edited is null || !Matches(edited, proof, desired.Issue))
            throw new InvalidDataException("Could not verify edited board.");

        var attachment = edited.Attachments.FirstOrDefault()?.Id;

        if (attachment.HasValue && (attachment == priorAttachment || attachment == post.Attachment))
            throw new InvalidDataException("The supplement was not replaced.");

        await SaveAsync(_state.Updated(post, proof, attachment));
        log.Outcome = "verified";
    }

    private async Task<ulong> CreateAsync(ITextChannel channel, Slot slot, CrabBoardMessage desired, ulong prefix)
    {
        var operation = _state.Find(slot) is { } previous && previous.Identity.Issue == desired.Issue ? "repair" : "create";
        Proof proof = desired.Proof;
        CheckUpload(proof, operation);

        // Bound a future receipt search by the actual channel history before we reserve the send.
        IEnumerable<IMessage> latest = await channel.GetMessagesAsync(limit: 1, options: _request)
            .FlattenAsync();

        var after = Math.Max(prefix, latest.FirstOrDefault()?.Id ?? 0);
        Attempt attempt = new Attempt(channel.Id, slot, Random.Shared.Next(minValue: 1, int.MaxValue), after, desired.Issue, proof);
        using ActivityLog log = BeginLog(operation, attempt);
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
        code is HttpStatusCode.BadRequest
            or HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden
            or HttpStatusCode.NotFound
            or HttpStatusCode.RequestEntityTooLarge
            or HttpStatusCode.TooManyRequests;

    private void CheckUpload(Proof proof, string operation)
    {
        if (proof.HasFile && (ulong)proof.Bytes > client.GetGuild(Guild).MaxUploadLimit)
            throw new Blocked(_destination, $"Gazette {operation} exceeds the guild upload limit.");
    }

    private async Task RecoverAsync(Attempt attempt)
    {
        // Reconcile in the original channel even when the configured destination has changed.
        try
        {
            await FindReceiptAsync(attempt);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && _state.Sending is not null)
        {
            // Preserve both diagnostics if access to the receipt and a separate redaction fail together.
            Blocked pending = ex as Blocked ?? Pending(attempt, ex.GetType().Name);

            try
            {
                await RefreshConfirmedPostsAsync();
            }
            catch (Exception edit) when (!ct.IsCancellationRequested)
            {
                var reason = edit is Blocked blocked ? blocked.Message : edit.GetType().Name;
                throw new Blocked(attempt.Channel, $"{pending.Message} Board update failed ({reason}).");
            }

            throw pending;
        }
    }

    private async Task FindReceiptAsync(Attempt attempt)
    {
        if (_state.Search is not { Finished: true })
            await SearchHistoryAsync(attempt);

        if (Searching)
            return;

        // A crash before the request and a lost response followed by deletion look identical.
        // Neither permits another create.
        if (_state.Search?.CandidateId is not { } id)
            throw Pending(attempt, _state.Search?.Ambiguous == true ? "multiple matching posts" : "no verifiable receipt");

        ITextChannel channel = await ChannelAsync(attempt.Channel);
        IUserMessage? receipt = await ReadAsync(channel, id, attempt);

        if (receipt is null || !SameText(receipt, attempt.Proof))
            throw Pending(attempt, "the matching post disappeared or changed");

        await ConfirmAsync(receipt, attempt);

        logger.Information(
            "Recovered crab {Slot} attempt {Attempt} in {ChannelId} as {MessageId}",
            attempt.Slot,
            attempt.Component,
            attempt.Channel,
            id);
    }

    private async Task SearchHistoryAsync(Attempt attempt)
    {
        ITextChannel channel = await ChannelAsync(attempt.Channel);
        var before = _state.Search?.Before ?? 0;

        IAsyncEnumerable<IReadOnlyCollection<IMessage>> pages = before == 0
            ? channel.GetMessagesAsync(ReceiptSearch.PageSize, options: _request)
            : channel.GetMessagesAsync(before, Direction.Before, ReceiptSearch.PageSize, options: _request);

        IMessage[] page = (await pages.FlattenAsync())
            .ToArray();

        var ids = page
            .Select(message => message.Id)
            .ToArray();

        IEnumerable<ulong> matches = page
            .Where(message => message.Id != settings.MessageId && Owned(message, Guild, channel.Id, _bot))
            .Where(message => Identifies(message, attempt) && SameText(message, attempt.Proof))
            .Select(message => message.Id);

        await SaveAsync(_state.SearchPage(ids, matches));
    }

    private async Task RefreshConfirmedPostsAsync()
    {
        // An unresolved create can block publication indefinitely. Still redact known posts in place.
        Post[] confirmed = _state.Active
            .Where(post => post.Identity.Channel == _destination && post.Identity.Slot != Slot.Register)
            .ToArray();

        if (confirmed.Length == 0)
            return;

        ITextChannel channel = await ChannelAsync(_destination);
        CrabBoards boards = await records.BoardsAsync(Guild, ct);

        foreach (Post post in confirmed)
        {
            CrabBoardMessage desired = post.Identity.Slot switch
            {
                Slot.Office => new CrabBoardMessage(CrabBoardText.Office(boards.Command, _icon)),
                Slot.Navy => new CrabBoardMessage(CrabBoardText.NavyList(boards.Seniority, _icon)),
                Slot.Gazette => await GazetteAsync(post.Identity.Issue!),
                _ => throw new InvalidOperationException("Unexpected board."),
            };

            if (post.Identity.Proof != desired.Proof)
                await UpdateIfPresentAsync(channel, post, desired);
        }
    }

    private static Blocked Pending(Attempt attempt, string reason) =>
        new Blocked(
            attempt.Channel,
            $"{attempt.Slot} attempt {attempt.Component} pending ({reason}). Check the original channel and leave matching posts intact.");

    internal sealed class Blocked(ulong channel, string reason) : Exception(reason)
    {
        internal ulong Channel => channel;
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
        if (await client.Rest.GetChannelAsync(id, _request) is ITextChannel channel
            && channel.Id == id
            && channel.GuildId == Guild
            && channel.GetChannelType() == ChannelType.Text)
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
        GazetteIssue? issue = attempt?.Issue;

        _operation = logger
            .ForContext("event_kind", "crab.publication")
            .ForContext("Operation", operation)
            .ForContext("ChannelId", attempt?.Channel ?? settings.ChannelId)
            .ForContext("Attempt", attempt?.Component)
            .ForContext("Slot", attempt?.Slot.ToString() ?? "Legacy")
            .ForContext("Issue", issue?.Number)
            .ForContext("From", issue?.From)
            .ForContext("Through", issue?.Through);

        Diagnostics.Information("Crab publication attempt");
        return new ActivityLog(Diagnostics);
    }

    private sealed class ActivityLog(ILogger log) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();

        internal string Outcome { get; set; } = "failed";

        /// <summary>Logs the outcome and elapsed time even when the publication operation throws.</summary>
        public void Dispose() =>
            log.Information("Crab publication {Outcome} in {ElapsedMs} ms", Outcome, Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
    }
}