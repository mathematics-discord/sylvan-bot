using System.Text.Json;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>An appointment without a stored name or an implied historical rank.</summary>
/// <param name="Officer">Permanent service number and revision when named.</param>
/// <param name="AppointedAtUtc">Effective instant of the committed naming.</param>
public sealed record CrabWatch(GazetteDay.Officer Officer, DateTimeOffset AppointedAtUtc)
{
    /// <summary>Reads the latest committed appointment, even if the name has since been cleared.</summary>
    /// <param name="watches">Current appointment or legacy list in commit order.</param>
    /// <returns>The live Officer of the Watch or a vacancy.</returns>
    public static Optional<CrabWatch> Current(string? watches)
    {
        List<CrabWatch> pending = Read(watches);
        return pending.Count == 0 ? default : new Optional<CrabWatch>(pending[^1]);
    }

    /// <summary>Replaces the live watch after the preceding period has been captured.</summary>
    /// <param name="named">Officer just named, with the confirmed revision and appointment time.</param>
    /// <returns>A single appointment in the existing JSON array format.</returns>
    public static string Appoint(Crab named)
    {
        CrabWatch latest = new CrabWatch(new GazetteDay.Officer(named.ServiceNumber, named.NameRevision), named.NamedAtUtc.Value);
        return JsonSerializer.Serialize(new[] { latest });
    }

    private static List<CrabWatch> Read(string? watches) =>
        watches is null ? [] : JsonSerializer.Deserialize<List<CrabWatch>>(watches) ?? throw new InvalidDataException("Invalid Watch appointments.");
}
