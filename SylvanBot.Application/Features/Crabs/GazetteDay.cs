using System.Text.Json;
using System.Text.Json.Serialization;

namespace SylvanBot.Application.Features.Crabs;

public sealed record GazetteDay(int Version, DateOnly Date, GazetteDay.Change[] Changes, GazetteDay.Grade[] Grades)
{
    public static GazetteDay Close(
        DateOnly date,
        IEnumerable<Change> changes,
        IEnumerable<CrabPromotion> promotions,
        IReadOnlyDictionary<int, Crab> officers)
    {
        Change[] accessions = changes
            .Where(change => change.Sequence > 1 && GazetteIssue.Day(change.Start) == date)
            .OrderBy(change => change.Sequence)
            .ToArray();
        Grade[] grades = promotions
            .Where(row => row.ToGrade is >= 1 and < 10 && GazetteIssue.Day(row.OccurredAtUtc) == date)
            .GroupBy(row => row.ServiceNumber)
            .Select(group => group
                .OrderByDescending(row => row.ToGrade)
                .ThenBy(row => row.OccurredAtUtc)
                .ThenBy(row => row.InteractionId)
                .First())
            .GroupBy(row => row.ToGrade)
            .OrderByDescending(group => group.Key)
            .Select(group => new Grade(group.Key, Order(group, officers)))
            .ToArray();
        return new GazetteDay(1, date, accessions, grades);
    }

    public static GazetteDay Read(string json) =>
        JsonSerializer.Deserialize<GazetteDay>(json) is { Version: 1 } day ? day : throw new InvalidDataException("Unknown Gazette format.");

    public string Write() => JsonSerializer.Serialize(this);

    public IEnumerable<int> ServiceNumbers()
    {
        foreach (Change change in Changes)
        {
            yield return change.Incoming.Number;
            yield return change.Outgoing.Number;
        }

        foreach (Grade grade in Grades)
            foreach (Officer officer in grade.Officers)
                yield return officer.Number;
    }

    private static Officer[] Order(IEnumerable<CrabPromotion> promotions, IReadOnlyDictionary<int, Crab> officers) =>
        promotions
            .Select(row => new Officer(row.ServiceNumber, row.NameRevision))
            .Select(officer => (Officer: officer, Name: officer.CurrentName(officers)))
            .OrderByDescending(row => row.Name.HasValue)
            .ThenBy(row => row.Name.ValueOrDefault, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(row => row.Officer.Number)
            .Select(row => row.Officer)
            .ToArray();

    public sealed record Change(long Sequence, DateTimeOffset Start, Officer Incoming, Officer Outgoing, bool Restoration);

    public sealed record Grade(int Rank, Officer[] Officers);

    public sealed record Officer([property: JsonPropertyName("n")] int Number, [property: JsonPropertyName("r")] long? Revision)
    {
        public Optional<string> CurrentName(IReadOnlyDictionary<int, Crab> officers) =>
            officers.TryGetValue(Number, out Crab? crab) && crab.NameRevision == Revision ? crab.Name : default;
    }
}
