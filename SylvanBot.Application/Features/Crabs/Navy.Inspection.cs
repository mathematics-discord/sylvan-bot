using static SylvanBot.Application.Features.Crabs.NavyResult;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class Navy
{
    internal bool CanName(ulong summonerId) =>
        _personnel
            .Count(crab => crab.NamedBy.TryGet(out ulong id) && id == summonerId)
        < CrabOffer.Limit;

    private Inspection InspectNext(NavyCall call, Func<int, int> next)
    {
        if (CanName(call.SummonerId))
        {
            // Personnel are indexed by service number, independent of seniority.
            Crab? first = Array.Find(_personnel, officer => Available(officer, call.NowUtc));

            if (first is not null)
                return Inspect(call, ByServiceNumber(first.ServiceNumber), offer: true);
        }
        else
        {
            Crab[] eligible = _personnel
                .Where(officer => officer.NamedBy.TryGet(out ulong id) && id == call.SummonerId)
                .Where(officer => officer.ServiceNumber != Incumbent)
                .ToArray();

            if (eligible.Length > 0)
                return Inspect(call, ByServiceNumber(eligible[next(eligible.Length)].ServiceNumber), offer: false);
        }

        // The fallback confers no rights and cannot overwrite somebody else's reservation.
        return Inspect(call, AtPosition(2 + next(Strength - 1)), offer: false);
    }

    private bool Available(Crab officer, DateTimeOffset now) =>
        officer.Active
        && officer.ServiceNumber != Incumbent
        && !officer.Name.HasValue
        && (officer.OfferExpiresUtc is null || officer.OfferExpiresUtc <= now);

    private Inspection Inspect(NavyCall call, RankedCrab officer, bool offer)
    {
        Crab original = officer.Crab;
        DateTimeOffset now = call.NowUtc.ToUniversalTime();

        Crab inspected = original with
        {
            Inspections = checked(original.Inspections + 1), FirstSeenUtc = original.FirstSeenUtc.HasValue ? original.FirstSeenUtc : now,
        };

        if (offer)
            inspected = inspected with { OfferId = call.InteractionId, OfferExpiresUtc = now.AddMinutes(10) };

        Dispatch score = call.Score([officer], _ranks, CancellationToken.None);
        return new Inspection(score, officer, new CrabChange(original, inspected), new Navy(this, inspected), offer);
    }
}