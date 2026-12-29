using SylvanBot.Application.Features.Crabs;
using SylvanBot.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabSummon;

namespace SylvanBot.Tests.Features.Crabs;

/// <summary>Checks call visibility, one-message results, cooldown, and record wording.</summary>
public sealed class CrabTests
{
    /// <summary>An early attempt leaves the original deadline and record intact.</summary>
    [Test]
    public void ARefusedCallKeepsTheOriginalDeadlineAndPersonalBest()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        DateTimeOffset retryAt = start.AddSeconds(390);
        NavyCall early = new NavyCall(1, retryAt.AddTicks(-1), start, new CrabScore(42));

        early.CheckCooldown().Value.RetryAtUtc.ShouldBe(retryAt);
        early.PersonalBest.Value.ShouldBe(new CrabScore(42));
        (early with { NowUtc = retryAt }).CheckCooldown().HasValue.ShouldBeFalse();
    }

    /// <summary>The displayed deadline rounds up to the first available whole second.</summary>
    /// <param name="milliseconds">Fractional milliseconds in the retry time.</param>
    /// <param name="timestamp">Expected Discord timestamp in seconds.</param>
    [TestCase(0, 390)]
    [TestCase(1, 391)]
    public void CooldownShowsTheFirstAvailableWholeSecond(int milliseconds, int timestamp)
    {
        DateTimeOffset retryAt = DateTimeOffset.UnixEpoch.AddSeconds(390).AddMilliseconds(milliseconds);
        CrabPresentation.Cooldown(retryAt).ShouldBe($"You can call upon the crabs again <t:{timestamp}:R>.");
    }

    /// <summary>Every size retains the caller, score, portrait coverage, and correct threshold in a single result.</summary>
    /// <param name="count">Number of officers answering.</param>
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(67)]
    [TestCase(68)]
    [TestCase(134)]
    [TestCase(135)]
    [TestCase(5000)]
    public void EveryCrabIsDelivered(int count)
    {
        Navy navy = Navy.Commission(1, _ => 0)
            .Mobilise(count, _ => 0);

        int[] crew = Enumerable.Range(count == 1 ? 2 : 1, count)
            .Reverse()
            .ToArray();

        NavyResult result = navy.Resolve(new NavyCall(42, DateTimeOffset.UnixEpoch), crew);

        Accepted accepted = result switch
        {
            NavyResult.Inspection inspection => new Accepted(inspection.Dispatch, inspection.Officer, default),
            NavyResult.Expedition trip => AcceptedVoyage(trip),
            _ => throw new InvalidOperationException(),
        };

        CrabResult draw = CrabResult.Render(accepted, Icon, new Dictionary<int, Crab>(), "");
        draw.Text.Length.ShouldBeLessThanOrEqualTo(4000);
        draw.Text.ShouldContain($"<@42> · {count} crab");
        draw.Text.ShouldContain($"{accepted.Dispatch.Score.Cp} CP");
        draw.Text.Contains("1 in 420", StringComparison.Ordinal).ShouldBe(count > 67);
        draw.Text.Contains("Distinction", StringComparison.Ordinal).ShouldBe(count > 1);
        draw.Grand.ShouldBe(count > 1);
        CrabPresentation.Best(accepted).ShouldBeEmpty();

        if (count <= 68)
            draw.Text.Split("<:crab_").Length.ShouldBe(count + 1);

        if (count == 5000)
        {
            draw.Text.ShouldContain("Grand Armada");
            draw.Text.ShouldContain("50%");
            draw.Text.ShouldContain($"{Icon("crab_midshipman")} × 3000");
            draw.Text.ShouldContain("**Midshipman** × 3000 · 3000 CP");
        }

        if (count == 2)
        {
            draw.Text.ShouldContain("Grand Ship");
            draw.Text.ShouldContain("little boat");
        }
    }

    /// <summary>The reference Armada fits all portraits without multipliers or a duplicate commander.</summary>
    [Test]
    public void MichelangeloCommandsAnArmada()
    {
        Navy navy = Navy.Commission(1, _ => 0)
            .Mobilise(Navy.Size, _ => 0);

        Crab[] officers = navy.Personnel.ToArray();
        officers[2318] = officers[2318] with { TiePosition = 21, Name = "Michelangelo", NamedBy = 99UL, NamedAtUtc = DateTimeOffset.UnixEpoch };
        officers[20] = officers[20] with { TiePosition = 2319 };
        navy = Navy.Reconstruct(1, officers, 1);
        int[] crew = [2319, 126, 127, 251, 252, .. Enumerable.Range(501, 9), .. Enumerable.Range(1001, 12), .. Enumerable.Range(2001, 41)];

        NavyResult.Expedition trip = navy.Resolve(new NavyCall(42, DateTimeOffset.UnixEpoch), crew)
            .Value.ShouldBeOfType<NavyResult.Expedition>();

        Dictionary<int, Crab> live = new Dictionary<int, Crab> { [2319] = officers[2318] };

        CrabResult draw = CrabResult.Render(
            AcceptedVoyage(trip),
            key => $"<:{key}:1234567890123456789>",
            live,
            "",
            new CrabBoardMembers(_ => "__bbm__"));

        draw.Text.ShouldContain("**Commodore** *Michelangelo* (Nº2319) · `__bbm__`");
        draw.Text.ShouldNotContain("<@99>");
        draw.Text.ShouldContain("213 CP");
        draw.Text.ShouldContain("**Midshipman** × 41 · 41 CP");
        draw.Text.Split("<:crab_").Length.ShouldBe(68);
        draw.Text.Length.ShouldBeLessThanOrEqualTo(4000);
        draw.Grand.ShouldBeFalse();

        Voyage voyage = new Voyage(trip.Formation, trip.Commander, trip.Manifest, trip.Honours, default);
        CrabManifest manifest = CrabManifest.Freeze(1, 2, trip.Dispatch, voyage);
        manifest.ScoringVersion.ShouldBe(2);
        manifest.NavySize.ShouldBe(5000);
        manifest.Distinction.ShouldBe(trip.Dispatch.Score.Distinction.Value);

        // Michelangelo answers as Nº 2319 but contributes position 21 to the score.
        int positionSum = crew
            .Sum(number => number == 2319 ? 21 : number);

        manifest.PositionSum.ShouldBe(positionSum);
    }

    /// <summary>Missing art leaves a crab for each participant, while revised names revert to service numbers.</summary>
    [Test]
    public void MissingPortraitsAndRemovedNamesRespectDispatchOrder()
    {
        Navy navy = Navy.Commission(1, _ => 0);
        Crab[] officers = navy.Personnel.ToArray();
        officers[1] = officers[1] with { Name = "First", NamedBy = 42UL, NamedAtUtc = DateTimeOffset.UnixEpoch };
        navy = Navy.Reconstruct(1, officers, 1);

        NavyResult.Expedition trip = navy.Resolve(new NavyCall(42, DateTimeOffset.UnixEpoch), [2, 32, 150, 31])
            .Value.ShouldBeOfType<NavyResult.Expedition>();

        CrabResult result = CrabResult.Render(AcceptedVoyage(trip), _ => "", new Dictionary<int, Crab>(), "");
        result.Text.ShouldContain("🦀🦀🦀🦀");
        result.Text.ShouldNotContain("First");
        result.Text.ShouldContain("**Admiral** Nº0002 has returned.");
    }

    /// <summary>A seniority tie-break still wins without exposing position sums.</summary>
    [Test]
    public void SeniorityWinHidesTheCalculation()
    {
        Navy navy = Navy.Commission(1, _ => 0);
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        CrabScore prior = new CrabScore(1, 512, 3, now.AddHours(-1));
        NavyCall call = new NavyCall(42, now, PersonalBest: prior);
        NavyResult.Inspection inspection = navy.Resolve(call, [2]).Value.ShouldBeOfType<NavyResult.Inspection>();
        Accepted accepted = new Accepted(inspection.Dispatch, inspection.Officer, prior);

        string best = CrabPresentation.Best(accepted);
        best.ShouldContain("New personal best!");
        best.ShouldContain("Your crew wins on seniority.");
        best.ShouldNotContain("position sum");
    }

    /// <summary>A count tie honours the percentile, even when the previous expedition had greater power.</summary>
    [Test]
    public void DistinctionCanBeatGreaterPower()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        CrabScore prior = new CrabScore(2, 100, 150, now.AddHours(-1), 100000, 200, 2);
        CrabScore score = new CrabScore(2, 90, 201, now, 100001, 5000, 2);
        Dispatch draw = new Dispatch(42, score, RecordChange.Improved, score, []);
        CrabPresentation.Best(new Accepted(draw, default, prior)).ShouldContain("Higher Distinction wins (50.0005% against 50%).");
    }

    /// <summary>Two halves preserve one unsigned ranking, even at the cutoff and with identical labels.</summary>
    /// <param name="count">Players before ranking and taking the top fifty.</param>
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(25)]
    [TestCase(26)]
    [TestCase(50)]
    [TestCase(51)]
    public void RegisterRanksBeforeSplitting(int count)
    {
        IQueryable<CrabBoards.Standing> players = Enumerable.Range(1, count)
            .Select(id => new CrabBoards.Standing { UserId = (ulong)id, Count = 67, Cp = 213, Distinction = 55210 })
            .Reverse()
            .AsQueryable();

        CrabBoards.Standing[] ordered = CrabBoards.Register(players)
            .ToArray();

        CrabBoardText boards = Boards(ordered, [], id => id is 25 or 26 ? "Twin" : $"Player {id}");
        string upper = boards.Register(lower: false);
        string lower = boards.Register(lower: true);
        upper.ShouldStartWith("## The Expedition Register · 1–25");
        lower.ShouldStartWith("## The Expedition Register · 26–50");
        lower.Contains("Appointments to the remaining places are invited.", StringComparison.Ordinal).ShouldBe(count <= 25);
        upper.Split("27.605%").Length.ShouldBe(Math.Min(count, 25) + 1);
        lower.Split("27.605%").Length.ShouldBe(Math.Clamp(count - 25, 0, 25) + 1);
        (upper + lower).ShouldNotContain("`User 51`");

        if (count > 25)
        {
            upper.ShouldContain("25. `Twin`");
            lower.ShouldContain("26. `Twin`");
        }
    }

    /// <summary>Username punctuation stays readable on the Register and both naming credits.</summary>
    [Test]
    public void InlineCodeKeepsUsernamePunctuation()
    {
        const ulong user = 992807158406189066;
        const string label = "`__bbm__`";
        CrabBoards.Standing player = new CrabBoards.Standing { UserId = user, Count = 56 };

        Crab named = new Crab(1, 2, 2, 9)
        {
            Active = true, Name = "Snow", NamedBy = user, NamedAtUtc = DateTimeOffset.UnixEpoch,
        };

        CrabBoardText boards = Boards([player], [new RankedCrab(named, 2, CrabRank.ForGrade(9))], _ => "__bbm__");
        boards.Register(false).ShouldContain(label);
        boards.NavyList(Icon).ShouldContain(label);
        boards.Office(Icon).ShouldContain(label);

        boards.NavyList(Icon).ShouldContain("*Snow* (Nº0002)");
        boards.NavyList(Icon).ShouldNotContain("1970");
    }

    /// <summary>Untrusted labels never create links or mentions.</summary>
    [Test]
    public void MemberLabelsRespectTheFinalEscapedBudget()
    {
        CrabBoards.Standing player = new CrabBoards.Standing { UserId = 12, Count = 1, Cp = 1 };
        string board = Boards([player], [], _ => "[Link](https://bad.dev)\n<@1>\\@here").Register(false);
        board.ShouldNotContain("<@");
        board.ShouldNotContain("@here");
        board.ShouldNotContain("https://");
        board.Split('\n').Length.ShouldBe(2);
        Boards([player], [], _ => null).Register(false).ShouldContain("`User 12`");
        Boards([player], [], _ => "Renamed").Register(false).ShouldContain("`Renamed`");
    }

    /// <summary>An unusable username falls back to the account ID.</summary>
    [Test]
    public void AnUnusableNameLeavesAReadableAccountLabel()
    {
        CrabBoards.Standing player = new CrabBoards.Standing { UserId = 1, Count = 1, Cp = 1 };
        Boards([player], [], _ => "\u200B\u200D\uFE0F").Register(false).ShouldContain("`User 1`");

        string cluster = "A" + new string('\u0301', 31);
        CrabBoardMembers members = new CrabBoardMembers(_ => cluster);
        members.Profile(1).ShouldBe("`User 1`");
        members.Profile(10001).ShouldBe("`User 10001`");
    }

    /// <summary>The Watch stays by service number after removal and the Navy List shows only the current credit.</summary>
    [Test]
    public void NavyAndWatchShowOnlyTheCurrentNamer()
    {
        Crab named = new Crab(1, 12, 2, 9)
        {
            Active = true,
            Name = "No Confidence",
            NamedBy = 19UL,
            NamedAtUtc = DateTimeOffset.UnixEpoch,
            Expeditions = 4,
            Adjustment = 1,
        };

        RankedCrab admiral = new RankedCrab(named, 2, CrabRank.ForGrade(9));
        CrabBoardText initial = Boards([], [admiral], _ => "Sylvan");
        initial.NavyList(Icon).ShouldContain("2. *No Confidence* (Nº0012) · 5 · `Sylvan`");
        initial.Office(Icon).ShouldContain("**Admiral** *No Confidence* (Nº0012) · `Sylvan`");

        RankedCrab cleared = admiral with { Crab = named with { Name = default, NamedBy = default, NamedAtUtc = default } };
        CrabBoardText redacted = Boards([], [cleared], _ => "Sylvan");
        redacted.Office(Icon).ShouldContain("**Admiral** Nº0012 · Appointed");
        redacted.NavyList(Icon).ShouldEndWith("2. Nº0012 · 5");

        RankedCrab renamed = admiral with { Crab = named with { NamedBy = 20UL } };
        Boards([], [renamed], _ => "New").NavyList(Icon).ShouldContain("`New`");
    }

    /// <summary>Compact rendering keeps every credit intact.</summary>
    [Test]
    public void FiftyLongNamesKeepEveryCredit()
    {
        NavyRanks ranks = new NavyRanks(200);

        RankedCrab[] officers = Enumerable.Range(1, 50)
            .Select(i => new RankedCrab(
                new Crab(1, i, i, 10)
                {
                    Name = new string('A', 32),
                    NamedBy = ulong.MaxValue - (ulong)i,
                    NamedAtUtc = DateTimeOffset.UnixEpoch,
                    Expeditions = long.MaxValue,
                },
                i,
                ranks.ForPosition(i)))
            .ToArray();

        string username = new string('_', 32);
        string[] pages = Boards([], officers, _ => username).NavyPages(Icon);
        pages.Length.ShouldBe(3);
        string text = string.Join("\n", pages);
        text.Split("Nº").Length.ShouldBe(51);
        text.Split(long.MaxValue.ToString()).Length.ShouldBe(51);
        text.ShouldNotContain("<@");

        foreach (string page in pages)
            page.Length.ShouldBeLessThanOrEqualTo(4000);

        text.Split($"`{username}`").Length.ShouldBe(51);
        text.ShouldNotContain("https://");
    }

    /// <summary>Clickable credits survive pagination. Only the final original post includes the subscriber role.</summary>
    [TestCase(1)]
    [TestCase(120)]
    public void GazetteKeepsCreditsSeparateFromCirculation(int count)
    {
        DateOnly date = new DateOnly(2026, 12, 20);
        DateTimeOffset start = GazetteIssue.Midnight(date);
        GazetteIssue issue = new GazetteIssue(1, date, date, date, 0, start, start.AddHours(8));

        GazetteDay.Officer[] officers = Enumerable.Range(1, count)
            .Select(i => new GazetteDay.Officer(i, 1))
            .ToArray();

        Dictionary<int, Crab> live = officers
            .ToDictionary(o => o.Number, o => new Crab(1, o.Number, o.Number, 1) { Name = "Snow", NamedBy = 42UL, NameRevision = 1 });

        GazetteDay day = new GazetteDay(4, date, [], [new GazetteDay.Grade(5, officers)], "All quiet.");
        GazetteClose.Figures figures = new GazetteClose.Figures(0, 0, 0, 0);
        GazettePaper paper = new GazettePaper(issue, day, null, null, figures, figures, []);
        GazettePress press = new GazettePress(paper, live, new CrabBoardMembers(_ => "namer"), Icon);
        GazettePaper.Page[] pages = press.Paginate();
        (pages.Length > 1).ShouldBe(count > 1);

        for (int part = 0; part < pages.Length; part++)
        {
            string original = press.Render(pages, part, announce: true, role: 99);
            original.Split("<@42>").Length.ShouldBe(part == 0 ? 2 : 1);
            original.Split("<@&99>").Length.ShouldBe(part == pages.Length - 1 ? 2 : 1);
            press.Render(pages, part, announce: false, role: 99).ShouldNotContain("<@");
        }
    }

    /// <summary>A long legacy issue shows the latest watch without exposing a replacement name.</summary>
    [Test]
    public void WatchSurvivesSummaryAndRedaction()
    {
        DateOnly first = new DateOnly(2026, 12, 20);
        GazetteIssue issue = new GazetteIssue(1, first.AddDays(40), first, first.AddDays(39), 1);
        Dictionary<int, Crab> live = new Dictionary<int, Crab> { [40] = new Crab(1, 40, 40, 1) { Name = "Replacement", NameRevision = 3 }, };

        GazetteDay[] days = Enumerable.Range(0, 40)
            .Select(i => GazetteDay.Close(
                first.AddDays(i),
                [],
                [],
                live,
                new CrabWatch(new GazetteDay.Officer(i + 1, 1), GazetteIssue.Midnight(first.AddDays(i)))))
            .ToArray();

        days[0] = days[0] with { Version = 2, Watch = null };
        string gazette = GazetteText.Render(issue, days, live, Icon, 99);
        gazette.Split("<@&99>").Length.ShouldBe(2);
        gazette.ShouldContain("Officer of the Watch · Nº0040");
        gazette.Length.ShouldBeLessThanOrEqualTo(4000);
        gazette.ShouldNotContain("Replacement");
        gazette.ShouldNotContain("watch is vacant");
        GazetteText.Masthead(issue).ShouldContain("N\u00BA 0001");
        GazetteText.Masthead(issue, legacy: true).ShouldContain("No. 0001");
    }

    private static string Icon(string key) => $"<:{key}:18446744073709551615>";

    private static Accepted AcceptedVoyage(NavyResult.Expedition trip) => new Accepted(
        trip.Dispatch,
        new Voyage(trip.Formation, trip.Commander, trip.Manifest, trip.Honours, default),
        default);

    private static CrabBoardText Boards(CrabBoards.Standing[] players, RankedCrab[] officers, Func<ulong, string?> name)
    {
        CrabBoards.Office office = new CrabBoards.Office(
            new Crab(1, 1, 1, 10),
            1,
            DateTimeOffset.UnixEpoch,
            default,
            new CrabRecords.ServiceTime(1, default, default));

        if (officers.Length > 0)
            office = office with { Watch = new CrabBoards.Watch(officers[0], DateTimeOffset.UnixEpoch) };

        CrabBoards boards = new CrabBoards(players, officers, office);
        return new CrabBoardText(boards, new CrabBoardMembers(boards, name));
    }
}