using System.Text.Json;
using System.Text.Json.Serialization;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Frozen proceedings for one issue or a legacy reporting day, independent of when the issue appears.</summary>
/// <param name="Version">Format version. Version one retains legacy copy until first reservation.</param>
/// <param name="Date">UTC date of the reported events.</param>
/// <param name="Changes">Handovers in order, excluding inauguration.</param>
/// <param name="Grades">Highest qualifying ordinary promotion per officer, grouped by descending grade.</param>
/// <param name="Editorial">Chosen command remark, absent for legacy proceedings.</param>
/// <param name="Watch">Closing appointment, absent for vacancies and editions predating the Watch.</param>
public sealed record GazetteDay(
    int Version,
    DateOnly Date,
    GazetteDay.Change[] Changes,
    GazetteDay.Grade[] Grades,
    string? Editorial = null,
    CrabWatch? Watch = null)
{
    /// <summary>Mandatory verdict when command returns to the opening holder after at least two changes.</summary>
    public const string NoNetChange = "There has been no net change in senior leadership.";

    private const string ImmediateReturn = "The outgoing Admiral has been advised to disregard the first of yesterday’s letters.";

    /// <summary>Freezes daily order, credit, and the editorial using event-time facts.</summary>
    /// <param name="date">UTC reporting day.</param>
    /// <param name="changes">Accessions with outgoing tenure starts when known.</param>
    /// <param name="promotions">Named ordinary promotions with the revisions held at dispatch.</param>
    /// <param name="officers">Current officers used only to sort names whose revisions still match.</param>
    /// <param name="watch">Last committed appointment before the reporting day ended, if any.</param>
    /// <returns>Version-three proceedings without display names.</returns>
    public static GazetteDay Close(
        DateOnly date,
        IEnumerable<Change> changes,
        IEnumerable<CrabPromotion> promotions,
        IReadOnlyDictionary<int, Crab> officers,
        Optional<CrabWatch> watch = default)
    {
        DateTimeOffset start = GazetteIssue.Midnight(date);
        return Close(start, start.AddDays(1), changes, promotions, officers, watch.ValueOrDefault, []) with { Version = 3 };
    }

    /// <summary>Freezes one whole interval, including catch-up and any daily maxima retained before cutover.</summary>
    /// <param name="start">Inclusive lower bound.</param>
    /// <param name="end">Exclusive upper bound.</param>
    /// <param name="changes">Accessions with their true outgoing term starts.</param>
    /// <param name="promotions">Timestamped promotions, including returns to an earlier grade.</param>
    /// <param name="officers">Personnel for revision-safe ordering only.</param>
    /// <param name="watch">Appointment immediately before the upper bound.</param>
    /// <param name="legacy">Whole legacy days inside this interval, in chronological order.</param>
    /// <returns>One editorial and one list of the highest earned grades across the period.</returns>
    public static GazetteDay Close(
        DateTimeOffset start,
        DateTimeOffset end,
        IEnumerable<Change> changes,
        IEnumerable<CrabPromotion> promotions,
        IReadOnlyDictionary<int, Crab> officers,
        CrabWatch? watch,
        GazetteDay[] legacy)
    {
        Change[] accessions = changes
            .Where(change => change.Sequence > 1 && change.Start >= start && change.Start < end)
            .OrderBy(change => change.Sequence)
            .ToArray();

        IEnumerable<(DateOnly Day, int Grade, Officer Officer)> earned = promotions
            .Where(row => row.OccurredAtUtc >= start && row.OccurredAtUtc < end)
            .OrderBy(row => row.OccurredAtUtc)
            .ThenBy(row => row.InteractionId)
            .Select(row => (Day: GazetteIssue.Day(row.OccurredAtUtc), Grade: row.ToGrade, Officer: new Officer(row.ServiceNumber, row.NameRevision)));

        // Daily maxima need no invented timestamps. A recorded day's winner also resolves a tie if some raw events were pruned.
        IEnumerable<(DateOnly Day, int Grade, Officer Officer)> retained = legacy
            .SelectMany(day => day.Grades
                .SelectMany(grade => grade.Officers
                    .Select(officer => (Day: day.Date, Grade: grade.Rank, Officer: officer))));

        Grade[] grades = retained
            .Concat(earned)
            .Where(row => row.Grade is >= 5 and < 10)
            .OrderBy(row => row.Day)
            .GroupBy(row => row.Officer.Number)
            .Select(group => group.MaxBy(row => row.Grade))
            .GroupBy(row => row.Grade)
            .OrderByDescending(group => group.Key)
            .Select(group => new Grade(group.Key, Order(group.Select(row => row.Officer), officers)))
            .ToArray();

        return new GazetteDay(Version: 4, GazetteIssue.Day(start), accessions, grades, ChooseEditorial(accessions), watch);
    }

    /// <summary>Restores a legacy or editorial-bearing day without reselecting its copy.</summary>
    /// <param name="json">Stored proceedings JSON.</param>
    /// <returns>The closed day with its original order and revisions.</returns>
    public static GazetteDay Read(string json) =>
        JsonSerializer.Deserialize<GazetteDay>(json) is { } day
        && (day.Version == 1 || day is { Version: 2 or 3 or 4, Editorial: not null })
            ? day
            : throw new InvalidDataException("Unknown Gazette format.");

    /// <summary>Serialises the frozen day without retaining names or transient tenure starts.</summary>
    /// <returns>Versioned proceedings JSON.</returns>
    public string Write() => JsonSerializer.Serialize(this);

    /// <summary>Enumerates officer references needed for revision checks.</summary>
    /// <returns>Service numbers in the day’s events, possibly repeated.</returns>
    public IEnumerable<int> ServiceNumbers()
    {
        if (Watch is not null)
            yield return Watch.Officer.Number;

        foreach (Change change in Changes)
        {
            yield return change.Incoming.Number;
            yield return change.Outgoing.Number;
        }

        foreach (Grade grade in Grades)
        foreach (Officer officer in grade.Officers)
            yield return officer.Number;
    }

    /// <summary>Selects copy from reliable legacy facts on first reservation.</summary>
    /// <returns>An upgraded day, or the original day if its editorial is already frozen.</returns>
    public GazetteDay WithEditorial() =>
        Version == 1 ? this with { Version = 2, Editorial = ChooseEditorial(Changes) } : this;

    /// <summary>Dates the chosen remark relative to the reserved issue.</summary>
    /// <param name="issueDate">Publication date printed on the masthead.</param>
    /// <returns>The frozen line with an explicit date for older correspondence.</returns>
    public string EditorialFor(DateOnly issueDate)
    {
        if (Editorial is null)
            throw new InvalidOperationException("Use the original issue copy for a legacy day.");

        if (!string.Equals(Editorial, ImmediateReturn, StringComparison.Ordinal) || Date == issueDate.AddDays(-1))
            return Editorial;

        return FormattableString.Invariant($"The outgoing Admiral has been advised to disregard the first of the letters of {Date:d MMMM yyyy}.");
    }

    private static string ChooseEditorial(Change[] changes)
    {
        const int suspendEngravingAt = 10;

        if (changes.Length >= 2 && changes[0].Outgoing.Number == changes[^1].Incoming.Number)
            return NoNetChange;

        if (changes.Length == 0)
            return "The Admiralty is satisfied that the present arrangements remain tolerable.";

        if (changes.Length >= suspendEngravingAt)
            return "Their Lordships have suspended the engraving of nameplates until further notice.";

        bool repeatedRestorations = changes
            .Where(change => change.Restoration)
            .GroupBy(change => change.Incoming.Number)
            .Any(returns => returns.Count() >= 3);

        if (repeatedRestorations)
            return "The Admiralty has authorised the purchase of a revolving door.";

        if (HasBriefTenure(changes))
            return "The customary inspection of the Fleet was regrettably curtailed.";

        if (Array.Exists(changes, change => change.Incoming.WasUnnamed))
            return "Enquiries into the identity of the commanding officer are proceeding satisfactorily.";

        if (HasImmediateReturn(changes))
            return "The outgoing Admiral has been advised to disregard the first letter.";

        return changes.Length == 1
            ? "The customary assurances of continuity have been issued."
            : "The Admiralty confirms that its succession arrangements have been extensively tested.";
    }

    private static bool HasImmediateReturn(Change[] changes)
    {
        for (int i = 1; i < changes.Length; i++)
            if (changes[i].Incoming.Number == changes[i - 1].Outgoing.Number)
                return true;

        return false;
    }

    private static bool HasBriefTenure(Change[] changes)
    {
        Change? previous = null;

        foreach (Change change in changes)
        {
            // Version one recorded accessions only. It cannot establish the first outgoing term’s start.
            DateTimeOffset? start = change.OutgoingStartedAtUtc;

            if (previous?.Sequence == change.Sequence - 1 && previous.Incoming.Number == change.Outgoing.Number)
                start ??= previous.Start;

            if (start.HasValue && change.Start >= start && change.Start - start < TimeSpan.FromMinutes(1))
                return true;

            previous = change;
        }

        return false;
    }

    private static Officer[] Order(IEnumerable<Officer> promotions, IReadOnlyDictionary<int, Crab> officers) =>
        promotions
            .Select(officer => (Officer: officer, Name: officer.CurrentName(officers)))
            .OrderByDescending(row => row.Name.HasValue)
            .ThenBy(row => row.Name.ValueOrDefault, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(row => row.Officer.Number)
            .Select(row => row.Officer)
            .ToArray();

    /// <summary>One change of command, dated by the incoming appointment.</summary>
    /// <param name="Sequence">Guild-wide appointment sequence.</param>
    /// <param name="Start">Effective UTC handover time.</param>
    /// <param name="Incoming">New holder at accession.</param>
    /// <param name="Outgoing">Relieved officer at handover.</param>
    /// <param name="Restoration">True if the incoming officer served before, including on an earlier day.</param>
    /// <param name="OutgoingStartedAtUtc">Actual start of the preceding tenure, used only at close and absent from stored copy.</param>
    public sealed record Change(
        long Sequence,
        DateTimeOffset Start,
        Officer Incoming,
        Officer Outgoing,
        bool Restoration,
        [property: JsonIgnore]
        DateTimeOffset? OutgoingStartedAtUtc = null);

    /// <summary>A group of ordinary promotions to the same grade.</summary>
    /// <param name="Rank">Numeric grade below supreme command.</param>
    /// <param name="Officers">Recipients in the order fixed at close.</param>
    public sealed record Grade(int Rank, Officer[] Officers);

    /// <summary>Historical reference that cannot reveal a replacement name.</summary>
    /// <param name="Number">Permanent service number from 1 to 5,000.</param>
    /// <param name="Revision">Name revision at the event, absent when unknown.</param>
    public sealed record Officer(
        [property: JsonPropertyName("n")]
        int Number,
        [property: JsonPropertyName("r")]
        long? Revision)
    {
        // Commission starts at zero. Assignments and removals alternate. A missing revision proves neither.
        internal bool WasUnnamed => Revision is >= 0 && Revision % 2 == 0;

        /// <summary>Resolves a display name without substituting a later assignment.</summary>
        /// <param name="officers">Live officers keyed by service number in this guild.</param>
        /// <returns>The name only when the recorded revision still matches.</returns>
        public Optional<string> CurrentName(IReadOnlyDictionary<int, Crab> officers) =>
            officers.TryGetValue(Number, out Crab? crab) && crab.NameRevision == Revision ? crab.Name : default;
    }
}