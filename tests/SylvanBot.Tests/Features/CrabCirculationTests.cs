using SylvanBot.Application.Features.Crabs;
using SylvanBot.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabPublication;

namespace SylvanBot.Tests.Features.Crabs;

/// <summary>Checks subscription intent and publication receipts without a Discord connection.</summary>
public sealed class CrabCirculationTests
{
    private const ulong Channel = 5;
    private const ulong Role = 6;
    private static readonly DateOnly First = new DateOnly(2026, 12, 19);
    private static readonly GazetteIssue Issue = new GazetteIssue(1, First.AddDays(2), First, First.AddDays(1), 0);
    private static readonly Proof Plain = new Proof("body", 0, null);

    /// <summary>A lost role-create acknowledgement can recover just the unique reserved role.</summary>
    [Test]
    public void NeverAdoptAnUnrelatedRoleOrGuessBetweenDuplicateAttempts()
    {
        const string intent = "crab-gazette-42";
        CrabPublisher.TemporaryRole([(1, "🦀"), (2, "📯")], intent).HasValue.ShouldBeFalse();
        CrabPublisher.TemporaryRole([(1, "🦀"), (2, intent)], intent).Value.ShouldBe(2UL);
        Should.Throw<InvalidOperationException>(() => CrabPublisher.TemporaryRole([(2, intent), (3, intent)], intent));
    }

    /// <summary>Only a confirmed present holder can enter circulation by manual grant.</summary>
    [Test]
    public void ObservedManualGrantsSurviveDeletionButVerifiedManualRemovalWins()
    {
        GazetteSubscriber observation = new GazetteSubscriber(1, 9, true, 0, null, false);
        observation.CanRecord(default, false).ShouldBeFalse();
        observation.CanRecord(default, true).ShouldBeTrue();
        GazetteSubscriber manual = observation.Observe(Role, true, true, false).Value;
        manual.Revision.ShouldBeGreaterThan(0L);
        manual.Pending(Role).ShouldBeFalse();
        manual.Pending(Role + 1).ShouldBeTrue();
        GazetteSubscriber away = manual.Observe(Role, false, false, false).Value;
        away.Pending(Role + 1).ShouldBeFalse();
        away.Observe(Role + 1, true, false, false).Value.Pending(Role + 1).ShouldBeTrue();
        manual.Observe(Role + 1, true, false, true).Value.Subscribed.ShouldBeTrue();
        manual.Observe(Role, true, false, true).HasValue.ShouldBeFalse();
    }

    /// <summary>A removal request supersedes an in-flight grant, including after replacement or a restart.</summary>
    [Test]
    public void ButtonChoicesAreIdempotentAndStaleWorkCannotUndoAnUnsubscribe()
    {
        GazetteSubscriber choice = GazetteSubscriber.Request(1, 9, true, 0);
        choice = GazetteSubscriber.Request(1, 9, true, choice.Revision);
        choice.Pending(Role).ShouldBeTrue();
        choice.Observe(Role, true, false, true).Value.Subscribed.ShouldBeTrue();
        GazetteSubscriber granted = choice.Observe(Role, true, true, false).Value;
        granted.Pending(Role).ShouldBeFalse();
        granted.Pending(Role + 1).ShouldBeTrue();
        GazetteSubscriber removed = GazetteSubscriber.Request(1, 9, false, granted.Revision);
        removed = GazetteSubscriber.Request(1, 9, false, removed.Revision);
        granted.CanRecord(removed, true).ShouldBeFalse();
        granted.CanRecord(default, true).ShouldBeFalse();
        removed.Observe(Role + 1, true, true, false).Value.Pending(Role + 1).ShouldBeTrue();
        removed.Observe(Role + 1, true, false, false).HasValue.ShouldBeFalse();
        GazetteSubscriber away = removed.Observe(Role, false, false, false).Value;
        away.Pending(Role).ShouldBeFalse();
        away.Observe(Role, true, true, false).Value.Subscribed.ShouldBeFalse();
        GazetteSubscriber delayed = new GazetteSubscriber(1, 9, true, 0, null, false);
        delayed.CanRecord(away, true).ShouldBeFalse();
        delayed.CanRecord(removed, true).ShouldBeFalse();
    }

    /// <summary>A second deletion invalidates the entire first batch while absent members wait for rejoin.</summary>
    [Test]
    public void RestoreResumesOnlyUnconfirmedGrantsForTheCurrentRole()
    {
        GazetteSubscriber[] choices = Enumerable.Range(1, 43)
            .Select(user => GazetteSubscriber.Request(1, (ulong)user, true, 0))
            .Select(row => row.Observe(Role, true, true, false).Value)
            .ToArray();

        for (var i = 0; i < 20; i++)
            choices[i] = choices[i].Observe(Role + 1, true, true, false).Value;

        choices[20] = choices[20].Observe(Role + 1, false, false, true).Value;
        choices.Count(row => row.Pending(Role + 1)).ShouldBe(22);
        choices.Count(row => row.Pending(Role + 2)).ShouldBe(42);
        choices[20].Observe(Role + 2, true, false, false).Value.Pending(Role + 2).ShouldBeTrue();
    }

    /// <summary>Stale papers and unverified layouts cannot authorise button choices after a channel move.</summary>
    [Test]
    public void OnlyTheCurrentVerifiedPostAcceptsButtons()
    {
        CrabPublication state = Read(null)
            .Begin(new Attempt(Channel, Slot.Gazette, 3, 0, Issue, Plain))
            .Confirm(Channel, 10, null, true);

        Post old = state.Find(Slot.Gazette)!;
        state.Accepts(Channel, old).ShouldBeFalse();
        state = state.Updated(old, Plain with { Controls = true }, null);
        Post current = state.Find(Slot.Gazette)!;
        state.Accepts(Channel, current).ShouldBeTrue();
        state.Accepts(Channel + 1, current).ShouldBeFalse();
        state.Accepts(Channel, current with { Id = 11 }).ShouldBeFalse();
        state.Accepts(Channel, old).ShouldBeFalse();
    }

    /// <summary>One reservation binds the notification across moves, incomplete uploads, and uncertain sends.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void AnIssueCanNotifyOnlyAtItsFirstPublication(bool supplement)
    {
        Proof proof = new Proof("paper", supplement ? 123 : 0, supplement ? "file" : null, true);
        ulong? file = supplement ? 12UL : null;
        Attempt first = new Attempt(Channel, Slot.Gazette, 39, 10, Issue, proof, Role);
        CrabPublication state = Read(null);
        state.FirstPublication(Issue).ShouldBeTrue();
        CrabPublication pending = Read(state.Begin(first).Write());
        pending.FirstPublication(Issue).ShouldBeFalse();
        pending.Sending!.NotifyRole.ShouldBe(Role);
        pending.Reject().FirstPublication(Issue).ShouldBeTrue();
        pending.Confirm(Channel, 11, null, false).FirstPublication(Issue).ShouldBeFalse();
        pending.Confirm(Channel + 1, 11, file, true).FirstPublication(Issue).ShouldBeFalse();

        CrabPublication found = pending.SearchPage([13, 11, 10], [11])
            .Confirm(Channel, 11, file, true);
        found.FirstPublication(Issue).ShouldBeFalse();
        found.FirstPublication(Issue with { Number = 2 }).ShouldBeTrue();

        Should.Throw<InvalidOperationException>(() => pending.RepairMissingPost());
        Should.Throw<InvalidOperationException>(() => pending.SearchPage([13, 11, 10], [13, 11]).RepairMissingPost());
        CrabPublication missing = pending.SearchPage([10], [])
            .RepairMissingPost();
        missing.Reserved.ShouldBe(Issue);
        missing.FirstPublication(Issue).ShouldBeFalse();
        missing.FirstPublication(Issue with { Number = 2 }).ShouldBeFalse();
    }

    /// <summary>After a pre-send crash only an exhaustive search permits a fresh lower Register.</summary>
    [Test]
    public void MissingRegisterRecoversAfterTheSavedHistoryBoundary()
    {
        Attempt lower = new Attempt(Channel, Slot.LowerRegister, 123, 100, null, Plain);
        CrabPublication partial = Read(null)
            .Begin(lower)
            .SearchPage([120, 119], []);
        partial.Search!.Finished.ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => partial.RepairMissingPost());

        CrabPublication absent = Read(partial.Write())
            .SearchPage([105, 100], [])
            .RepairMissingPost();
        absent.Begin(lower).Sending.ShouldBe(lower);

        CrabPublication found = partial.SearchPage([105, 100], [105]);
        Should.Throw<InvalidOperationException>(() => found.RepairMissingPost());
        Should.Throw<InvalidOperationException>(() => found.RepairMissingPost(106));
        found.RepairMissingPost(105).Sending.ShouldBeNull();
        found.Confirm(Channel, 105, null, true).Find(Slot.LowerRegister)!.Id.ShouldBe(105UL);
    }

    /// <summary>Legacy numeric slots keep their purpose. Rebuild only the displaced suffix after either half is lost.</summary>
    [TestCase(Slot.LowerRegister)]
    [TestCase(Slot.Register)]
    public void RestartDuringLayoutRepairKeepsTheOriginalIssueAndTheVerifiedPrefix(Slot missing)
    {
        const string legacy = """
            {"Active":[
             {"Identity":{"Channel":5,"Slot":0,"Component":10,"After":0,"Proof":{"TextHash":"old"}},"Id":10},
             {"Identity":{"Channel":5,"Slot":1,"Component":11,"After":10,"Proof":{"TextHash":"old"}},"Id":11},
             {"Identity":{"Channel":5,"Slot":2,"Component":12,"After":11,"Proof":{"TextHash":"old"}},"Id":12},
             {"Identity":{"Channel":5,"Slot":3,"Component":13,"After":12,"Proof":{"TextHash":"old"},
             "Issue":{"Number":1,"Published":"2026-12-21","From":"2026-12-19","Through":"2026-12-20","Copy":0}},"Id":13}
             ],"Retiring":[],"Sending":null,"Reserved":null}
            """;
        CrabPublication state = Read(legacy);
        state.Current.ShouldBe(Issue);
        state.Find(Slot.Office)!.Id.ShouldBe(11UL);
        state.Find(Slot.Navy)!.Id.ShouldBe(12UL);
        state.BoardsInOrder(Channel).ShouldBeFalse();
        state = ReplaceSuffix(state, Slot.LowerRegister, 20);
        state.Find(Slot.Register)!.Id.ShouldBe(10UL);
        state.Find(Slot.LowerRegister)!.Id.ShouldBe(20UL);
        state = ReplaceSuffix(state, missing, 30);
        state.Find(Slot.Register)!.Id.ShouldBe(missing == Slot.Register ? 30UL : 10UL);
        state.Active.Length.ShouldBe(5);
        state.Current.ShouldBe(Issue);
    }

    private static CrabPublication ReplaceSuffix(CrabPublication state, Slot missing, ulong id)
    {
        foreach (Slot slot in DisplayOrder[DisplayOrder.IndexOf(missing)..])
        {
            GazetteIssue? issue = slot == Slot.Gazette ? Issue : null;
            state.FirstPublication(Issue).ShouldBeFalse();
            Attempt replacement = new Attempt(Channel, slot, (int)id, id - 1, issue, Plain);
            state = state.Begin(replacement)
                .Confirm(Channel, id++, null, true);
            state = Read(state.Write());
            state.BoardsInOrder(Channel).ShouldBe(slot == Slot.Gazette);
        }

        return state;
    }
}
