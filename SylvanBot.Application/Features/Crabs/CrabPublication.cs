using System.Text.Json;
using System.Text.Json.Serialization;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Durable state of the ordered boards, outstanding send, and safe cleanup work.</summary>
/// <param name="Active">Confirmed posts keyed by slot and part.</param>
/// <param name="Retiring">Superseded or displaced posts still requiring verified cleanup.</param>
/// <param name="Sending">Reserved request whose outcome is unknown, or null if another create may begin.</param>
/// <param name="Reserved">Legacy daily issue awaiting reconciliation.</param>
/// <param name="Search">Progress reconciling the outstanding send, absent before the first history read.</param>
public sealed partial record CrabPublication(
    CrabPublication.Post[] Active,
    CrabPublication.Post[] Retiring,
    CrabPublication.Attempt? Sending,
    GazetteIssue? Reserved,
    CrabPublication.ReceiptSearch? Search = null)
{
    /// <summary>Persistent identifiers in the publication JSON. Never renumber these to change the display order.</summary>
    public enum Slot
    {
        /// <summary>Top callers in the Expedition Register.</summary>
        Register = 0,

        /// <summary>Incumbent and lifetime service in supreme command.</summary>
        Office = 1,

        /// <summary>Fifty most senior officers.</summary>
        Navy = 2,

        /// <summary>Latest verified issue, once one is due.</summary>
        Gazette = 3,

        /// <summary>Places 26 through 50, immediately following the upper Register.</summary>
        LowerRegister = 4,
    }

    /// <summary>The required relative order of the bot’s posts. Other messages can intervene.</summary>
    public static ReadOnlySpan<Slot> DisplayOrder => [Slot.Register, Slot.LowerRegister, Slot.Office, Slot.Navy, Slot.Gazette];

    /// <summary>Gets issue whose complete post has been confirmed, or null before first publication.</summary>
    [JsonIgnore]
    public GazetteIssue? Current => Find(Slot.Gazette)?.Identity.Issue;

    /// <summary>Reads a saved checkpoint including older attempts without a search cursor.</summary>
    /// <param name="json">Stored publication JSON, or null before the first board.</param>
    /// <returns>Restored state or an empty board set.</returns>
    public static CrabPublication Read(string? json) => json is null
        ? new CrabPublication([], [], Sending: null, Reserved: null)
        : JsonSerializer.Deserialize<CrabPublication>(json) ?? throw new InvalidDataException("Invalid publication checkpoint.");

    /// <summary>Serialises the checkpoint without names or rendered content.</summary>
    /// <returns>JSON for the guild’s publication column.</returns>
    public string Write() => JsonSerializer.Serialize(this);

    /// <summary>Looks up the confirmed post for a board.</summary>
    /// <param name="slot">Position in the board order.</param>
    /// <returns>The active post, or null if this slot has never been confirmed.</returns>
    /// <param name="part">Zero-based part of a multipart board.</param>
    public Post? Find(Slot slot, int part = 0) => Array.Find(Active, post => post.Identity.Slot == slot && post.Identity.Part == part);

    /// <summary>Only the current complete paper in its configured destination accepts subscriber actions.</summary>
    public bool Accepts(ulong? destination, Post verified) =>
        verified.Identity.Channel == destination && verified.Identity.Proof.Controls && SubscriptionPost == verified;

    /// <summary>Only the first attempt at an as-yet undelivered part can notify its assigned recipients.</summary>
    /// <param name="issue">Issue to be created, never a replacement of the current paper.</param>
    /// <param name="part">Zero-based part in the reserved layout.</param>
    /// <returns>True if no previous send of this part could have notified anyone.</returns>
    public bool FirstPublication(GazetteIssue issue, int part = 0) =>
        Sending is null && Reserved is null && part == FirstUnsent && issue.Number == (Current?.Number ?? 0) + 1
        && (Prepared is null || Prepared.Issue == issue);

    /// <summary>Resumes the prepared edition before considering a later deadline.</summary>
    /// <param name="settings">Commissioning and legacy coverage state.</param>
    /// <param name="now">Observation time, in any offset.</param>
    /// <returns>The next issue, absent if caught up or awaiting reconciliation.</returns>
    public Optional<GazetteIssue> Next(CrabSettings settings, DateTimeOffset now)
    {
        if (Sending is not null || settings.CommissionedAtUtc is not { } first || DailyConflict is not null)
            return default;

        return Prepared is null ? GazetteIssue.Due(now, first, Current) : Prepared.Issue;
    }

    /// <summary>Checks whether the confirmed set permits cleanup of superseded posts.</summary>
    /// <param name="destination">Configured leaderboard channel.</param>
    /// <returns>True when all required posts follow one another there and no reserved replacement remains.</returns>
    public bool BoardsInOrder(ulong destination)
    {
        ulong previous = 0;
        foreach (Slot slot in DisplayOrder)
        {
            if (slot == Slot.Gazette && Current is null)
                break;

            var count = slot switch
            {
                Slot.Navy => NavyParts,
                Slot.Gazette => Printed?.Pages.Length ?? 1,
                _ => 1,
            };
            for (var part = 0; part < count; part++)
            {
                Post? post = Find(slot, part);
                if (post is null || !post.Follows(destination, previous))
                    return false;

                previous = post.Id;
            }
        }

        return Reserved is null;
    }

    /// <summary>Reserves a single create. Save this checkpoint before contacting Discord.</summary>
    /// <param name="attempt">Identity and expected content of the proposed post.</param>
    /// <returns>State that blocks further creates pending confirmation or definite rejection.</returns>
    /// <exception cref="InvalidOperationException">A send is unresolved, or the issue and slot do not agree.</exception>
    public CrabPublication Begin(Attempt attempt)
    {
        if (Sending is not null || attempt.Slot == Slot.Gazette != attempt.Issue is not null)
            throw new InvalidOperationException("Conflicting publication attempt.");

        if (attempt.Issue is { EndUtc: not null })
            CheckPage(attempt);

        return this with { Sending = attempt, Search = null };
    }

    /// <summary>Releases a send only after conclusive non-delivery.</summary>
    /// <returns>The same prepared issue, with the rejected part still eligible for notification.</returns>
    public CrabPublication Reject() => this with { Sending = null, Search = null };

    /// <summary>
    /// A complete search found no surviving copy. A permanent slot can be recreated, and a missing Gazette retains
    /// its number for silent repair. An incomplete or ambiguous search never permits a new send.
    /// </summary>
    /// <param name="deleted">Unique candidate now confirmed deleted, or null for an exhausted search with no candidate.</param>
    public CrabPublication RepairMissingPost(ulong? deleted = null)
    {
        if (Sending is null || Search is not { Finished: true, Ambiguous: false } || Search.CandidateId != deleted)
            throw new InvalidOperationException("No completed search for a missing post.");

        if (Sending.Issue is not null && Sending.Issue == Prepared?.Issue)
            return AfterAttempt(Sending);

        GazetteIssue? reserve = Sending.Issue is { } issue && issue != Current ? issue : Reserved;
        return this with { Sending = null, Search = null, Reserved = reserve };
    }

    /// <summary>Forgets a retired post after confirming deletion or absence.</summary>
    /// <param name="id">Message that no longer needs cleanup.</param>
    /// <returns>State with all other retirement evidence intact.</returns>
    public CrabPublication Cleaned(ulong id)
    {
        Post[] remaining = Retiring
            .Where(post => post.Id != id)
            .ToArray();

        return this with { Retiring = remaining };
    }

    /// <summary>Excludes older, active, and superseded posts from receipt matching.</summary>
    /// <param name="channel">Observed channel ID.</param>
    /// <param name="id">Observed message ID.</param>
    /// <param name="component">Observed text component ID.</param>
    /// <returns>True if the identifiers fit this send. Ownership and content require independent checks.</returns>
    public bool Candidate(ulong channel, ulong id, int component)
    {
        return Sending is { } attempt
            && attempt.Channel == channel
            && id > attempt.After
            && component == attempt.Component
            && !Array.Exists(Active, post => post.Id == id)
            && !Array.Exists(InPrint, post => post.Id == id)
            && !Array.Exists(Retiring, post => post.Id == id);
    }

    /// <summary>Advances one descending history page, retaining a possible match until uniqueness is established.</summary>
    /// <param name="messageIds">All message IDs on the fetched page.</param>
    /// <param name="matches">Owned IDs with the reserved component marker. A unique candidate still needs full verification.</param>
    /// <returns>Progress to checkpoint before reading another page. Only a unique candidate can be adopted.</returns>
    public CrabPublication SearchPage(ulong[] messageIds, IEnumerable<ulong> matches)
    {
        Attempt attempt = Sending ?? throw new InvalidOperationException("No outstanding publication.");
        ReceiptSearch search = Search ?? new ReceiptSearch();

        if (search.Finished)
            return this;

        var oldest = messageIds
            .DefaultIfEmpty(0UL)
            .Min();

        // Even a short page can stop above the boundary. Continue until a successful empty read or the saved floor.
        var reachedStart = oldest <= attempt.After;
        var candidate = search.CandidateId;

        foreach (var id in matches)
        {
            if (id == candidate || !Candidate(attempt.Channel, id, attempt.Component))
                continue;

            if (candidate.HasValue)
                return this with { Search = new ReceiptSearch(oldest, CandidateId: null, Finished: true, Ambiguous: true) };

            candidate = id;
        }

        return this with { Search = new ReceiptSearch(oldest, candidate, reachedStart) };
    }

    /// <summary>Records an observed post. Only complete delivery to the configured channel advances the active slot.</summary>
    /// <param name="destination">Current channel, which may have changed after reservation.</param>
    /// <param name="id">Verified message following the reserved prefix.</param>
    /// <param name="attachment">Observed supplement ID, absent on text-only posts.</param>
    /// <param name="complete">Whether all required content and attachment checks passed.</param>
    /// <returns>Updated board state or retirement evidence for a partial or displaced post.</returns>
    public CrabPublication Confirm(ulong destination, ulong id, ulong? attachment, bool complete)
    {
        Attempt attempt = MatchReceipt(id);
        Post post = new Post(attempt, id, attachment);
        var verified = post.IsComplete(destination, complete);

        if (attempt.Issue?.EndUtc is not null && attempt.Issue == Prepared?.Issue)
            return ConfirmPage(post, verified);

        var newIssue = attempt.Issue is not null && attempt.Issue != Current;

        // A displaced or partial issue still owns its number, but cannot advance coverage.
        if (!verified)
            return this with
            {
                Sending = null, Search = null, Retiring = [.. Retiring, post], Reserved = newIssue ? attempt.Issue : Reserved,
            };

        Post? previous = Find(attempt.Slot, attempt.Part);

        IEnumerable<Post> remaining = Active
            .Where(p => p != previous);

        return this with
        {
            Sending = null,
            Search = null,
            Reserved = newIssue ? null : Reserved,
            Active = [.. remaining, post],
            Retiring = previous is null ? Retiring : [.. Retiring, previous],
        };
    }

    /// <summary>Records a verified in-place edit without changing coverage.</summary>
    /// <param name="existing">Active post whose edit was checked.</param>
    /// <param name="proof">Expected content now present on Discord.</param>
    /// <param name="attachment">Verified replacement attachment ID, absent if the post is now plain.</param>
    /// <returns>Checkpoint with the edited post’s new evidence.</returns>
    public CrabPublication Updated(Post existing, Proof proof, ulong? attachment)
    {
        Post updated = existing with { Identity = existing.Identity with { Proof = proof, Announce = false, NotifyRole = null }, Attachment = attachment };

        if (Array.Exists(InPrint, post => post == existing))
            return this with { InPrint = Array.ConvertAll(InPrint, post => post == existing ? updated : post) };

        Post[] active = Active
            .Select(post => post == existing ? updated : post)
            .ToArray();

        return this with { Active = active };
    }

    private Attempt MatchReceipt(ulong id)
    {
        Attempt attempt = Sending ?? throw new InvalidOperationException("No outstanding publication.");

        if (Search is not null && (!Search.Finished || Search.CandidateId != id))
            throw new InvalidOperationException("Recovery requires a unique receipt across the entire search.");

        if (!Candidate(attempt.Channel, id, attempt.Component))
            throw new InvalidOperationException("A replacement must follow the confirmed prefix.");

        return attempt;
    }

    /// <summary>A proposed checkpoint or send outcome to reconcile against the latest guild settings.</summary>
    public union Update(CrabPublication, Receipt, Rejection);

    /// <summary>Progress of a bounded search for one positively identified post.</summary>
    /// <param name="Before">Exclusive upper message ID for the next page, zero before searching.</param>
    /// <param name="CandidateId">Sole match so far, absent for zero or multiple matches.</param>
    /// <param name="Finished">True after reaching the history boundary or detecting a duplicate.</param>
    /// <param name="Ambiguous">True if distinct posts matched the same request.</param>
    public sealed record ReceiptSearch(ulong Before = 0, ulong? CandidateId = null, bool Finished = false, bool Ambiguous = false)
    {
        /// <summary>Maximum messages examined per recovery pass.</summary>
        public const int PageSize = 100;
    }

    /// <summary>A positively identified Discord message awaiting a durable decision.</summary>
    /// <param name="Id">Discord message ID.</param>
    /// <param name="Attachment">Observed file ID or null if missing.</param>
    /// <param name="Complete">Whether text, components, and required file metadata match the reservation.</param>
    public sealed record Receipt(ulong Id, ulong? Attachment, bool Complete);

    /// <summary>A definitive send rejection. A timeout or missing history is insufficient.</summary>
    public sealed record Rejection;

    /// <summary>Fingerprints of the intended post, retained without the rendered names.</summary>
    /// <param name="TextHash">SHA-256 of the UTF-8 text component.</param>
    /// <param name="Bytes">Supplement length in bytes, zero without a file.</param>
    /// <param name="FileHash">SHA-256 of the supplement, absent for text-only posts.</param>
    /// <param name="Controls">True for the new two-button paper. Older reservations remain verifiable without a row.</param>
    public sealed record Proof(string TextHash, int Bytes, string? FileHash, bool Controls = false)
    {
        /// <summary>Gets a value indicating whether publication requires a complete supplement.</summary>
        [JsonIgnore]
        public bool HasFile => FileHash is not null;
    }

    /// <summary>Identity fixed before one Discord create and retained with any resulting post.</summary>
    /// <param name="Channel">Channel where the request was made.</param>
    /// <param name="Slot">Purpose of the post.</param>
    /// <param name="Component">Random ID on the identifying text component.</param>
    /// <param name="After">Exclusive lower message bound including the confirmed board prefix.</param>
    /// <param name="Issue">Exact issue for a Gazette, otherwise null.</param>
    /// <param name="Proof">Expected text and supplement fingerprints.</param>
    /// <param name="NotifyRole">Sole role allowed to receive a notification on this first issue attempt.</param>
    /// <param name="Part">Zero-based part of an ordered board or issue.</param>
    /// <param name="Announce">True only for the original, potentially notifying impression.</param>
    public sealed record Attempt(
        ulong Channel,
        Slot Slot,
        int Component,
        ulong After,
        GazetteIssue? Issue,
        Proof Proof,
        ulong? NotifyRole = null,
        int Part = 0,
        bool Announce = false)
    {
        /// <summary>Rechecks the destination and issue before the send becomes outstanding.</summary>
        /// <param name="destination">Currently configured channel.</param>
        /// <param name="current">Last confirmed issue, eligible for repair.</param>
        /// <param name="due">Issue currently eligible for publication, if any.</param>
        /// <returns>True for a valid destination and a board, repair, or still-due issue.</returns>
        public bool CanReserve(ulong? destination, GazetteIssue? current, Optional<GazetteIssue> due) =>
            Channel == destination && (Issue is null || Issue == current || Issue == due.ValueOrDefault);

        internal bool MatchesPage(bool firstSend, bool last) =>
            Announce == firstSend && Proof.Controls == last && NotifyRole.HasValue == (firstSend && last);
    }

    /// <summary>Receipt kept until the post is safely replaced and removed.</summary>
    /// <param name="Identity">Origin and last verified content.</param>
    /// <param name="Id">Discord message ID.</param>
    /// <param name="Attachment">Last observed attachment ID, absent when no file was present.</param>
    public sealed record Post(Attempt Identity, ulong Id, ulong? Attachment)
    {
        /// <summary>Checks the saved evidence for a supplement whose attachment ID alone cannot establish its contents.</summary>
        /// <param name="desired">Content intended for this edit.</param>
        /// <param name="observedAttachment">ID returned by the latest Discord read.</param>
        /// <returns>True for text-only output or an unchanged, previously confirmed file. The message shape is checked separately.</returns>
        public bool VerifiesFile(Proof desired, ulong? observedAttachment) =>
            !desired.HasFile || (Identity.Proof == desired && Attachment.HasValue && Attachment == observedAttachment);

        /// <summary>Checks relative order without requiring contiguous messages.</summary>
        /// <param name="channel">Expected leaderboard channel.</param>
        /// <param name="previous">ID of the preceding confirmed post, or zero for the Register.</param>
        /// <returns>True if this message belongs to that channel and follows the prefix.</returns>
        public bool Follows(ulong channel, ulong previous) => Identity.Channel == channel && Id > previous;

        internal bool IsComplete(ulong destination, bool complete) =>
            destination == Identity.Channel && complete && Identity.Proof.HasFile == Attachment.HasValue;
    }
}
