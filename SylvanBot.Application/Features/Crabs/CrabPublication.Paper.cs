using System.Text.Json.Serialization;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial record CrabPublication
{
    /// <summary>Gets the frozen copy behind the current verified issue. Legacy posts have only daily proceedings.</summary>
    public GazettePaper? Printed { get; init; }

    /// <summary>Gets the next numbered issue, frozen before any part is sent.</summary>
    public GazettePaper? Prepared { get; init; }

    /// <summary>Gets verified parts of the prepared issue without replacing the circulating copy.</summary>
    public Post[] InPrint { get; init; } = [];

    /// <summary>Gets the first part whose notification rights have not been consumed or lost to uncertainty.</summary>
    public int FirstUnsent { get; init; }

    /// <summary>Gets the number of posts in the last completed Navy List.</summary>
    public int NavyParts { get; init; } = 1;

    /// <summary>Gets the sole post accepting subscription changes, on the last page of the current issue.</summary>
    [JsonIgnore]
    public Post? SubscriptionPost => Find(Slot.Gazette, (Printed?.Pages.Length ?? 1) - 1);

    /// <summary>Gets evidence that a daily issue may already own the founding number.</summary>
    [JsonIgnore]
    public GazetteIssue? DailyConflict
    {
        get
        {
            if (Sending?.Issue is { EndUtc: null } pending)
                return pending;

            if (Reserved is not null)
                return Reserved;

            if (Current is { EndUtc: null } current)
                return current;

            return Array.Find(Retiring, post => post.Identity.Issue is { EndUtc: null })?.Identity.Issue;
        }
    }

    /// <summary>Retires surplus Navy pages only after every replacement page has been verified.</summary>
    /// <param name="count">New positive page count.</param>
    /// <returns>The updated board order and any new cleanup evidence.</returns>
    public CrabPublication FinishNavy(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        bool Surplus(Post post) => post.Identity.Slot == Slot.Navy && post.Identity.Part >= count;

        return this with
        {
            NavyParts = count,
            Active = Array.FindAll(Active, post => !Surplus(post)),
            Retiring = [.. Retiring, .. Array.FindAll(Active, Surplus)],
        };
    }

    /// <summary>Looks up a verified post in the new impression or the existing set.</summary>
    /// <param name="slot">Board or newspaper.</param>
    /// <param name="issue">Exact newspaper identity, absent for permanent boards.</param>
    /// <param name="part">Zero-based page number.</param>
    /// <returns>Receipt for this page, if it has been verified.</returns>
    public Post? Page(Slot slot, GazetteIssue? issue, int part) =>
        issue is not null && issue == Prepared?.Issue
            ? Array.Find(InPrint, post => post.Identity.Part == part)
            : Find(slot, part);

    /// <summary>Promotes a complete, ordered paper to current and releases its predecessor for cleanup.</summary>
    /// <param name="destination">Current leaderboard channel.</param>
    /// <returns>Checkpoint to commit atomically with retention of the new reporting interval.</returns>
    public CrabPublication FinishIssue(ulong destination)
    {
        GazettePaper paper = Prepared ?? throw new InvalidOperationException("No issue is in print.");

        if (Sending is not null || InPrint.Length == 0 || InPrint.Length != paper.Pages.Length || FirstUnsent != InPrint.Length)
            throw new InvalidOperationException("The Gazette is incomplete.");

        CrabPublication next = this with
        {
            Printed = paper,
            Prepared = null,
            FirstUnsent = 0,
            InPrint = [],
            Active = [.. Array.FindAll(Active, post => post.Identity.Slot != Slot.Gazette), .. InPrint],
            Retiring = [.. Retiring, .. Array.FindAll(Active, post => post.Identity.Slot == Slot.Gazette)],
        };

        if (next.Current != paper.Issue || !next.BoardsInOrder(destination) || next.SubscriptionPost?.Identity.Proof.Controls != true)
            throw new InvalidOperationException("The new Gazette is displaced, out of order, or missing its buttons.");

        return next;
    }

    private void CheckPage(Attempt attempt)
    {
        var pending = attempt.Issue == Prepared?.Issue;
        GazettePaper paper = (pending ? Prepared : Printed) ?? throw new InvalidOperationException("Unknown issue.");

        if (attempt.Issue != paper.Issue || (uint)attempt.Part >= paper.Pages.Length)
            throw new InvalidOperationException("Unknown Gazette page.");

        if (pending && attempt.Part > FirstUnsent)
            throw new InvalidOperationException("An earlier Gazette page still needs delivery.");

        var last = attempt.Part == paper.Pages.Length - 1;
        var firstSend = pending && attempt.Part == FirstUnsent;

        if (!attempt.MatchesPage(firstSend, last))
            throw new InvalidOperationException("Invalid Gazette notification or controls.");
    }

    // Even an incomplete, displaced, or subsequently deleted impression may already have pinged its readers.
    private CrabPublication AfterAttempt(Attempt attempt) => this with
    {
        Sending = null, Search = null, FirstUnsent = attempt.Announce ? attempt.Part + 1 : FirstUnsent,
    };

    private CrabPublication ConfirmPage(Post post, bool verified)
    {
        CrabPublication next = AfterAttempt(post.Identity);

        if (!verified)
            return next with { Retiring = [.. Retiring, post] };

        Post? previous = Array.Find(InPrint, p => p.Identity.Part == post.Identity.Part);

        return next with
        {
            InPrint = [.. Array.FindAll(InPrint, p => p != previous), post], Retiring = previous is null ? Retiring : [.. Retiring, previous],
        };
    }
}