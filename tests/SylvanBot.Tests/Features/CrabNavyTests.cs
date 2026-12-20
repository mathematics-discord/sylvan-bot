using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.NavyResult;

namespace SylvanBot.Tests.Features.Crabs;

/// <summary>Acceptance cases for Order 02 using only permanent personnel and deterministic draws.</summary>
public sealed class CrabNavyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);
    private static readonly NavyCall Call = new NavyCall(42, Now, InteractionId: 777);

    /// <summary>Each scaled grade has a first and last place, and every place is covered once.</summary>
    [Test]
    public void GradeBoundariesPartitionEveryActiveStrength()
    {
        Dictionary<int, int> totals = new Dictionary<int, int> { [200] = 3491, [500] = 5214, [1000] = 7278, [2000] = 11147, [5000] = 20184 };

        for (var strength = 200; strength <= 5000; strength++)
        {
            NavyRanks ranks = new NavyRanks(strength);
            var last = 0;
            var cp = 0;

            for (var grade = 10; grade >= 0; grade--)
            {
                CrabRank rank = ranks.ForPosition(last + 1);
                rank.Grade.ShouldBe(grade);
                ranks.ForPosition(rank.LastPosition).ShouldBe(rank);
                cp += (rank.LastPosition - last) * rank.Cp;
                last = rank.LastPosition;
            }

            last.ShouldBe(strength);

            if (totals.TryGetValue(strength, out var expected))
                cp.ShouldBe(expected);
        }
    }

    /// <summary>Retains high service numbers, prior holders and genuine service in the transfer fixture.</summary>
    [Test]
    public void TransferUsesTheUnionThenLowestAvailableNumbers()
    {
        int[] population = [2801, 1644, 453, 86, 13, 2, 1];
        int[] named = [17, 10, 0, 4, 0, 1, 0];
        Crab[] officers = new Crab[Navy.Size];
        var n = 0;

        for (var voyages = 0; voyages < population.Length; voyages++)
        for (var i = 0; i < population[voyages]; i++)
        {
            Crab officer = new Crab(1, n + 1, Navy.Size - n, 10) { Expeditions = voyages };
            officers[n++] = i < named[voyages] ? Name(officer, Now) : officer;
        }

        officers[4000] = officers[4000] with { Commands = 1, Inspections = 10 };
        Navy navy = Navy.ConvertRoster(1, officers, 5000, [4123, 5000, 4123]);
        navy.Strength.ShouldBe(200);
        navy.Incumbent.ShouldBe(5000);
        navy.Find(4123).Active.ShouldBeTrue();
        navy.Find(4001).ShouldBe(officers[4000]);
        navy.Find(87).Active.ShouldBeTrue();
        navy.Find(88).Active.ShouldBeFalse();

        Crab[] roster = navy.Personnel.ToArray();
        roster
            .Count(c => c.Active && !c.Name.HasValue)
            .ShouldBe(168);

        for (var i = 0; i < roster.Length; i++)
            roster[i].ShouldBe(officers[i] with { Active = roster[i].Active });
    }

    /// <summary>Transfer must supply 100 unnamed officers where possible and keep every qualifying officer.</summary>
    [TestCase(101, 201)]
    [TestCase(201, 301)]
    [TestCase(4999, 5000)]
    [TestCase(5000, 5000)]
    public void TransferDoesNotTruncateLargeNamedUnions(int named, int expected)
    {
        Crab[] officers = Enumerable.Range(1, Navy.Size)
            .Select(i => new Crab(1, i, i, 10))
            .Select(crab => crab.ServiceNumber <= named ? Name(crab, Now) : crab)
            .ToArray();

        Navy navy = Navy.ConvertRoster(1, officers, 1, [1]);
        navy.Strength.ShouldBe(expected);
    }

    /// <summary>A later donor can be a new admission. Donors and recipients keep all actual service.</summary>
    [Test]
    public void RecallUsesTheGrowingListAndCannotUnseatTheIncumbent()
    {
        Crab[] officers = Commission().Personnel.ToArray();
        officers[0] = officers[0] with { Expeditions = 10 };
        officers[1] = officers[1] with { Expeditions = 1 };
        officers[200] = officers[200] with { Expeditions = 2, CareerHigh = 0 };
        officers[202] = officers[202] with { Expeditions = 2, CareerHigh = 1 };
        Navy before = Navy.Reconstruct(1, officers, 1);
        Navy expanded = before.Mobilise(204, bound => bound switch { 200 => 0, 201 => 200, 202 => 1, _ => 2 });
        expanded.Find(201).Adjustment.ShouldBe(7);
        expanded.Find(201).Expeditions.ShouldBe(2);
        expanded.Find(202).Seniority.ShouldBe(8);
        expanded.Find(202).FirstSeenUtc.HasValue.ShouldBeFalse();
        expanded.Find(202).CareerHigh.ShouldBe(expanded.ByServiceNumber(202).Rank.Grade);
        expanded.Find(203).Seniority.ShouldBe(2);
        expanded.Find(204).Seniority.ShouldBe(0);
        expanded.Find(1).ShouldBe(officers[0]);
        before.Find(202).CareerHigh.ShouldBe(-1);

        Expedition voyage = expanded.Resolve(Call, [201, 202]).Value.ShouldBeOfType<Expedition>();
        voyage.Navy.Find(201).Expeditions.ShouldBe(3);
        voyage.Navy.Find(201).Seniority.ShouldBe(10);
        voyage.Navy.Incumbent.ShouldBe(1);
        voyage.Honours.ShouldBeEmpty();
    }

    /// <summary>The draw always includes the incumbent in the pool, never requiring the incumbent to sail.</summary>
    [TestCase(2, Formation.Ship)]
    [TestCase(10, Formation.Ship)]
    [TestCase(11, Formation.Squadron)]
    [TestCase(20, Formation.Squadron)]
    [TestCase(21, Formation.TaskGroup)]
    [TestCase(30, Formation.TaskGroup)]
    [TestCase(31, Formation.Flotilla)]
    [TestCase(40, Formation.Flotilla)]
    [TestCase(41, Formation.Fleet)]
    [TestCase(66, Formation.Fleet)]
    [TestCase(67, Formation.Armada)]
    public void GrandCommandsAreCreditedOnlyWhenTheFlagSails(int count, Formation formation)
    {
        Navy navy = Commission();
        Expedition grand = Draw(navy, count, offset: 0);
        Expedition ordinary = Draw(navy, count, offset: 1);
        grand.Formation.ShouldBe(formation);
        ordinary.Formation.ShouldBe(formation);
        grand.IsGrand.ShouldBeTrue();
        ordinary.IsGrand.ShouldBeFalse();
        Crab admiral = grand.Navy.AtPosition(1).Crab;
        admiral.Commands.ShouldBe(1);
        admiral.GrandShipCommands.ShouldBe(formation == Formation.Ship ? 1 : 0);
        admiral.GrandSquadronCommands.ShouldBe(formation == Formation.Squadron ? 1 : 0);
        admiral.GrandTaskGroupCommands.ShouldBe(formation == Formation.TaskGroup ? 1 : 0);
        admiral.GrandFlotillaCommands.ShouldBe(formation == Formation.Flotilla ? 1 : 0);
        admiral.GrandFleetCommands.ShouldBe(formation == Formation.Fleet ? 1 : 0);
        admiral.GrandArmadaCommands.ShouldBe(formation == Formation.Armada ? 1 : 0);
        ordinary.Navy.Find(1).Expeditions.ShouldBe(0);
    }

    /// <summary>Credit all officers once, preserving both inaugural command and each recalled high.</summary>
    [TestCase(200)]
    [TestCase(201)]
    [TestCase(5000)]
    public void EntireDeploymentsMobiliseBeforeScoring(int count)
    {
        Navy navy = Commission();
        Expedition result = Draw(navy, count, offset: 0);
        result.Dispatch.Score.NavySize.Value.ShouldBe(count);
        result.Dispatch.Score.Distinction.Value.ShouldBe(100000);
        result.Dispatch.Score.ScoringVersion.ShouldBe(2);
        result.Navy.Strength.ShouldBe(count);
        result.Navy.Incumbent.ShouldBe(navy.Incumbent);
        result.Changes.Length.ShouldBe(count);
        result.Changes.ShouldAllBe(c => c.Final.Expeditions == 1 && c.Final.CareerHigh >= 0);
        result.Changes
            .Select(c => c.Original.ServiceNumber)
            .ShouldBeUnique();
        result.Changes
            .Sum(c => c.Final.Commands)
            .ShouldBe(1);
        result.Honours.ShouldBeEmpty();
    }

    /// <summary>Exact reference vectors for both scoring eras, including the shared population at 41.</summary>
    [TestCase(2, 200, 2, 100, 50, 3, 250, 55210)]
    [TestCase(2, 200, 2, 1, 199, 1025, 201, 198012)]
    [TestCase(2, 200, 67, 2, 3, 1049, 6767, 98986)]
    [TestCase(2, 200, 199, 2, 1, 2467, 20099, 529)]
    [TestCase(1, 5000, 2, 1200, 2000, 3, 4400, 105232)]
    [TestCase(2, 5000, 2, 1200, 2000, 3, 4400, 105918)]
    [TestCase(1, 5000, 40, 12, 125, 216, 97980, 170100)]
    [TestCase(1, 5000, 41, 14, 124, 218, 102254, 167512)]
    [TestCase(2, 5000, 41, 14, 124, 218, 102254, 167512)]
    [TestCase(2, 5000, 67, 25, 75, 246, 167500, 120590)]
    [TestCase(2, 5000, 5000, 1, 1, 20184, 12502500, 100000)]
    public void DistinctionMatchesOrderTwo(int version, int strength, int count, int first, int stride, int cp, int sum, int expected)
    {
        NavyRanks ranks = new NavyRanks(strength);
        int[] crew = Enumerable.Range(0, count)
            .Select(i => first + (i * stride))
            .ToArray();
        crew
            .Sum(position => ranks.ForPosition(position).Cp)
            .ShouldBe(cp);
        crew
            .Sum()
            .ShouldBe(sum);
        Distinction.Calculate(version, strength, count, cp, sum).ShouldBe(expected);
    }

    /// <summary>Count dominates exact Distinction. Missing and sampled zero are different.</summary>
    [Test]
    public void HigherDistinctionCanBeatHigherPower()
    {
        CrabScore best = new CrabScore(2, 3, 250, Now, 55210, 200, 2);
        best.Beats(best with { Cp = 4, Distinction = 55209 }).ShouldBeTrue();
        best.Beats(best with { Cp = 2, PositionSum = 200 }).ShouldBeTrue();
        best.Beats(best with { PositionSum = 251 }).ShouldBeTrue();
        best.Beats(best with { AchievedAtUtc = Now.AddSeconds(1) }).ShouldBeTrue();
        best.Beats(best).ShouldBeFalse();
        best.Beats(new CrabScore(3)).ShouldBeFalse();
        CrabScore zero = best with { Distinction = 0 };
        zero.Beats(new CrabScore(2)).ShouldBeTrue();
    }

    /// <summary>Unsigned IDs settle ties across both the split and the cut at fifty.</summary>
    [Test]
    public void RegisterUsesOneTotalOrderBeforeTakingFifty()
    {
        var lower = Enumerable.Range(1, 49)
            .Select(i => (ulong)i);
        ulong[] users = [ulong.MaxValue, 1UL << 63, .. lower];
        var players = users
            .Select(id => new CrabBoards.Standing { UserId = id, Count = 2, Cp = 3, Distinction = 1, Sum = 200, Achieved = Now })
            .AsQueryable();

        var ordered = CrabBoards.Register(players)
            .Select(row => row.UserId)
            .ToArray();
        ordered.Length.ShouldBe(50);
        ordered[24].ShouldBe(25UL);
        ordered[25].ShouldBe(26UL);
        ordered[^1].ShouldBe(1UL << 63);
    }

    /// <summary>Cancellation aborts the reference stream without affecting the next sample or any service.</summary>
    [Test]
    public void CancelledSamplingDiscardsTheEntireOperation()
    {
        Navy navy = Commission();
        var trials = 0;
        Should.Throw<OperationCanceledException>(() => navy.Call(Call, () => ++trials < 67 ? 0 : 0.99, _ => 0, new CancellationToken(true)));
        navy.AtPosition(1).Crab.Expeditions.ShouldBe(0);
        Distinction.Calculate(2, 200, 67, 1049, 6767).ShouldBe(98986);
    }

    /// <summary>A full set of live reservations permits an inspection without a second promise.</summary>
    [Test]
    public void OrdinaryFallbackPreservesAnEarlierReservation()
    {
        Crab[] officers = Commission().Personnel.ToArray();

        for (var i = 1; i < 200; i++)
            officers[i] = officers[i] with { OfferId = (ulong)i, OfferExpiresUtc = Now.AddMinutes(1) };

        Inspection fallback = Inspect(Navy.Reconstruct(1, officers, 1), Call);
        fallback.Offered.ShouldBeFalse();
        fallback.Change.Final.OfferId.ShouldBe(1UL);
        fallback.Change.Final.Inspections.ShouldBe(1);
    }

    /// <summary>Reservations expire at equality, follow the lowest service number and never prevent sailing.</summary>
    [Test]
    public void InspectionsReserveSeparateOfficersUntilExpiry()
    {
        Inspection first = Inspect(Commission(), Call);
        first.Change.Final.OfferId.ShouldBe(Call.InteractionId);
        first.Change.Final.OfferExpiresUtc.ShouldBe(Now.AddMinutes(10));
        first.Dispatch.Score.Distinction.HasValue.ShouldBeFalse();
        first.Dispatch.Score.NavySize.Value.ShouldBe(200);
        first.Officer.Crab.ServiceNumber.ShouldBe(2);
        Inspection second = Inspect(first.Navy, Call with { SummonerId = 7, InteractionId = 778 });
        second.Officer.Crab.ServiceNumber.ShouldBe(3);
        Inspection later = Inspect(second.Navy, Call with { NowUtc = Now.AddMinutes(10), InteractionId = 779 });
        later.Officer.Crab.ServiceNumber.ShouldBe(2);
        later.Change.Final.OfferId.ShouldBe(779UL);
        Expedition trip = later.Navy.Resolve(Call, [2, 3]).Value.ShouldBeOfType<Expedition>();
        trip.Navy.Find(2).OfferId.ShouldBe(779UL);
    }

    /// <summary>A caller at quota is reunited with a named subordinate and cannot claim an offer.</summary>
    [Test]
    public void QuotaInspectionsExcludeTheIncumbent()
    {
        Crab[] officers = Commission().Personnel.ToArray();

        for (var i = 0; i < 16; i++)
            officers[i] = Name(officers[i], Now);

        Inspection own = Inspect(Navy.Reconstruct(1, officers, 1), Call);
        own.Officer.Crab.ServiceNumber.ShouldBe(2);
        own.Dispatch.Reunions.ShouldBe([own.Officer]);
        own.Offered.ShouldBeFalse();
    }

    /// <summary>Late closure ignores tomorrow and carries the closing anchor across quiet days.</summary>
    [Test]
    public void WatchClosesByDayAndRedactsReassignedNames()
    {
        DateOnly day = GazetteIssue.Day(Now);
        Crab first = Name(Commission().Find(2), Now);
        Crab second = Name(Commission().Find(3), Now.AddDays(1));
        string appointments = CrabWatch.Appoint(null, first);
        appointments = CrabWatch.Appoint(appointments, second);
        appointments = CrabWatch.Appoint(appointments, second with { ServiceNumber = 4 });
        CrabWatch.Current(appointments).Value.Officer.Number.ShouldBe(4);
        var today = CrabWatch.Close(appointments, day);
        today.Holder.Value.Officer.Number.ShouldBe(2);
        GazetteDay issue = GazetteDay.Close(day, [], [], new Dictionary<int, Crab>(), today.Holder);
        GazetteDay.Read(issue.Write()).Watch.ShouldBe(today.Holder.Value);
        Crab renamed = first with { Name = "Later", NameRevision = 3 };
        today.Holder.Value.Officer.CurrentName(new Dictionary<int, Crab> { [2] = renamed }).HasValue.ShouldBeFalse();
        var tomorrow = CrabWatch.Close(today.Remaining, day.AddDays(1));
        var quiet = CrabWatch.Close(tomorrow.Remaining, day.AddDays(2));
        quiet.Holder.Value.Officer.Number.ShouldBe(4);
        quiet.Holder.ShouldBe(tomorrow.Holder);
        GazetteDay legacy = issue with { Version = 2, Watch = null };
        GazetteDay.Read(legacy.Write()).Watch.ShouldBeNull();
    }

    private static Navy Commission() => Navy.Commission(1, _ => 0);

    private static Crab Name(Crab officer, DateTimeOffset now) =>
        officer with { Name = "Susan", NameRevision = 1, NamedBy = 42UL, NamedAtUtc = now };

    private static Inspection Inspect(Navy navy, NavyCall call) =>
        navy.Call(call, () => 0.99, _ => 0).Value.ShouldBeOfType<Inspection>();

    private static Expedition Draw(Navy navy, int count, int offset)
    {
        var trials = 0;
        Expedition result = navy.Call(Call, () => ++trials < count ? 0 : 0.99, _ => offset).Value.ShouldBeOfType<Expedition>();
        trials.ShouldBe(Math.Min(count, Navy.Size - 1));
        return result;
    }
}