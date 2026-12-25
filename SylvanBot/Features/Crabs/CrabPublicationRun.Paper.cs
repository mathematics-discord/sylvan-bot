using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabPublication;
using static SylvanBot.Features.Crabs.CrabBoardMessage;

namespace SylvanBot.Features.Crabs;

internal sealed partial class CrabPublicationRun
{
    // The final receipt is fresh. Recheck the rest before releasing the previous issue for deletion.
    private async Task VerifyEarlierPartsAsync(ITextChannel channel)
    {
        int last = _state.InPrint.Length - 1;

        foreach (Post post in _state.InPrint)
        {
            if (post.Identity.Part == last)
                continue;

            IUserMessage? message = await ReadAsync(channel, post.Id, post.Identity);

            if (message is null || !Matches(message, post.Identity.Proof, post.Identity.Issue))
                throw new InvalidDataException("An earlier part of the new Gazette changed or disappeared during printing.");
        }
    }

    private async Task RefreshDailyCopyAsync(ITextChannel channel)
    {
        if (_state.Current is not { EndUtc: null } issue || _state.SubscriptionPost is not { } post || post.Identity.Channel != _destination)
            return;

        CrabBoardMessage desired = await LegacyCopyAsync(issue);
        await UpdateIfPresentAsync(channel, post, desired);
    }

    private async Task MaintainPaperAsync(ITextChannel channel, GazettePaper paper, ulong prefix)
    {
        GazettePress press = await PressAsync(paper);

        if (paper.Pages.Length == 0)
        {
            paper = paper with { Pages = press.Paginate() };
            await SaveAsync(_state with { Prepared = paper });
        }

        for (int part = 0; part < paper.Pages.Length; part++)
        {
            CrabBoardMessage desired = Compose(paper, press, part);
            prefix = await MaintainAsync(channel, Slot.Gazette, desired, prefix, reuse: false);
        }
    }

    private async Task<GazettePress> PressAsync(GazettePaper paper)
    {
        int[] numbers = paper.Proceedings.ServiceNumbers()
            .Distinct()
            .ToArray();

        IReadOnlyDictionary<int, Crab> live = await records.OfficersAsync(Guild, numbers, ct);
        return new GazettePress(paper, live, CrabBoardMembers.FromSocket(client, Guild), _icon);
    }

    private CrabBoardMessage Compose(GazettePaper paper, GazettePress press, int part)
    {
        bool last = part == paper.Pages.Length - 1;
        string? supplement = last && part > 0 ? press.Supplement() : null;
        bool announce = _state.FirstPublication(paper.Issue, part);
        Post? existing = _state.Page(Slot.Gazette, paper.Issue, part);
        Proof? original = null;

        if (announce || existing?.Identity.Announce == true)
        {
            CrabPresentation.Notice notice = press.Render(paper.Pages, part, announce: true, settings.GazetteRoleId);
            CrabBoardMessage impression = new CrabBoardMessage(notice.Text, paper.Issue, supplement, part, last, notice.Users);

            if (announce)
                return impression;

            // A verified first impression may keep its original mentions. Edits and replacements use usernames.
            original = impression.Proof;
        }

        CrabPresentation.Notice silent = press.Render(paper.Pages, part, announce: false, role: null);
        return new CrabBoardMessage(silent.Text, paper.Issue, supplement, part, last) { Original = original };
    }

    private async Task<Blocked> DailyConflictAsync(Attempt attempt)
    {
        if (_state.Search?.CandidateId is not { } id)
            return Pending(attempt, "daily issue may already have notified readers. Founding Nº 0001 suspended");

        ITextChannel channel = await ChannelAsync(attempt.Channel);
        IUserMessage? copy = await ReadAsync(channel, id, attempt);

        string reason = copy is not null && Matches(copy, attempt.Proof, attempt.Issue)
            ? $"verified daily copy {id} conflicts with founding Nº 0001"
            : $"uncertain daily copy {id} requires reconciliation before founding Nº 0001";

        return Pending(attempt, reason);
    }

    // A blocked send must still permit name removals on verified posts. Never create a second copy here.
    private async Task RefreshConfirmedPostsAsync()
    {
        ITextChannel channel = await ChannelAsync(_destination);
        CrabBoards boards = await records.BoardsAsync(Guild, ct);
        CrabBoardText text = new CrabBoardText(boards, client, Guild);
        string[] navy = text.NavyPages(_icon);

        foreach (Post post in _state.Active)
        {
            if (post.Identity.Channel != _destination)
                continue;

            CrabBoardMessage? desired = post.Identity.Slot switch
            {
                Slot.Register when _state.Find(Slot.LowerRegister) is not null => new CrabBoardMessage(text.Register(lower: false)),
                Slot.LowerRegister => new CrabBoardMessage(text.Register(lower: true)),
                Slot.Office => new CrabBoardMessage(text.Office(_icon)),
                Slot.Navy when post.Identity.Part < navy.Length => new CrabBoardMessage(navy[post.Identity.Part], part: post.Identity.Part),
                Slot.Gazette when post.Identity.Issue is { EndUtc: null } legacy => await LegacyCopyAsync(legacy),
                _ => null,
            };

            if (desired is not null && post.Identity.Proof != desired.Proof)
                await UpdateIfPresentAsync(channel, post, desired);
        }

        if (_state.Printed is { } printed)
            await RefreshPaperAsync(channel, printed, _state.Active);

        if (_state.Prepared is { } prepared && _state.InPrint.Length > 0)
            await RefreshPaperAsync(channel, prepared, _state.InPrint);
    }

    private async Task RefreshPaperAsync(ITextChannel channel, GazettePaper paper, Post[] posts)
    {
        GazettePress press = await PressAsync(paper);

        foreach (Post post in posts)
        {
            if (post.Identity.Channel != channel.Id || post.Identity.Issue != paper.Issue)
                continue;

            CrabBoardMessage desired = Compose(paper, press, post.Identity.Part);

            if (post.Identity.Proof != desired.Proof && post.Identity.Proof != desired.Original)
                await UpdateIfPresentAsync(channel, post, desired);
        }
    }

    private async Task<CrabBoardMessage> LegacyCopyAsync(GazetteIssue issue)
    {
        GazetteDay[] days = await records.ProceedingsAsync(Guild, issue, ct);

        int[] numbers = days
            .SelectMany(day => day.ServiceNumbers())
            .Distinct()
            .ToArray();

        IReadOnlyDictionary<int, Crab> live = await records.OfficersAsync(Guild, numbers, ct);
        CrabBoardMembers members = CrabBoardMembers.FromSocket(client, Guild);
        GazetteText paper = GazetteText.Render(issue, days, live, _icon, settings.GazetteRoleId, members);
        return new CrabBoardMessage(paper.Text, issue, paper.Supplement, controls: true);
    }
}