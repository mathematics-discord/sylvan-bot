using System.Text.Json;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>An appointment without a stored name or an implied historical rank.</summary>
/// <param name="Officer">Permanent service number and revision when named.</param>
/// <param name="AppointedAtUtc">Effective instant of the committed naming.</param>
public sealed record CrabWatch(GazetteDay.Officer Officer, DateTimeOffset AppointedAtUtc)
{
    /// <summary>Reads the latest committed appointment, even if the name has since been cleared.</summary>
    /// <param name="watches">Guild's closing anchor and outstanding daily appointments.</param>
    /// <returns>The live Officer of the Watch or a vacancy.</returns>
    public static Optional<CrabWatch> Current(string? watches)
    {
        List<CrabWatch> pending = Read(watches);
        return pending.Count == 0 ? default : new Optional<CrabWatch>(pending[^1]);
    }

    /// <summary>Records the final appointment for this UTC day in commit order.</summary>
    /// <param name="watches">Guild's closing anchor and outstanding daily appointments.</param>
    /// <param name="named">Officer just named, with confirmed revision and attribution time.</param>
    /// <returns>Updated settings document to save alongside the name.</returns>
    public static string Appoint(string? watches, Crab named)
    {
        List<CrabWatch> pending = Read(watches);
        CrabWatch latest = new CrabWatch(new GazetteDay.Officer(named.ServiceNumber, named.NameRevision), named.NamedAtUtc.Value);

        if (pending.Count > 0 && Day(pending[^1]) == Day(latest))
            pending[^1] = latest;
        else
            pending.Add(latest);

        return JsonSerializer.Serialize(pending);
    }

    /// <summary>Freezes a day's holder and keeps one closing anchor to carry across quiet days.</summary>
    /// <param name="watches">Guild's closing anchor and outstanding daily appointments.</param>
    /// <param name="day">Oldest unclosed day.</param>
    /// <returns>The holder at close and the appointments still needed by later days.</returns>
    public static (Optional<CrabWatch> Holder, string? Remaining) Close(string? watches, DateOnly day)
    {
        List<CrabWatch> pending = Read(watches);
        var anchor = pending.FindLastIndex(watch => Day(watch) <= day);

        if (anchor < 0)
            return (default, watches);

        return (pending[anchor], anchor == 0 ? watches : JsonSerializer.Serialize(pending[anchor..]));
    }

    private static DateOnly Day(CrabWatch watch) => GazetteIssue.Day(watch.AppointedAtUtc);

    private static List<CrabWatch> Read(string? watches) =>
        watches is null ? [] : JsonSerializer.Deserialize<List<CrabWatch>>(watches) ?? throw new InvalidDataException("Invalid Watch appointments.");
}