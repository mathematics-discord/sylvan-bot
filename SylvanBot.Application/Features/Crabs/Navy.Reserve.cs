namespace SylvanBot.Application.Features.Crabs;

public sealed partial class Navy
{
    /// <summary>Applies the one-time transfer criteria without awarding seniority or changing command.</summary>
    /// <param name="guildId">Guild of the existing Navy.</param>
    /// <param name="personnel">Full roster before conversion.</param>
    /// <param name="incumbent">Holder of the open tenure.</param>
    /// <param name="holders">All previous and present holders of supreme command.</param>
    /// <returns>The active appointments and remaining reserve, with historical highs preserved.</returns>
    public static Navy ConvertRoster(ulong guildId, IEnumerable<Crab> personnel, int incumbent, IEnumerable<int> holders)
    {
        ValidateNumber(incumbent);
        Crab[] officers = IndexOfficers(guildId, personnel);
        HashSet<int> admirals = new HashSet<int>(holders);

        if (!admirals.Contains(incumbent))
            throw new ArgumentException("Missing open tenure.", nameof(holders));

        foreach (int number in admirals)
            ValidateNumber(number);

        int strength = 0;

        foreach (Crab officer in officers)
        {
            bool qualifies = officer.Name.HasValue || officer.Expeditions >= 3 || admirals.Contains(officer.ServiceNumber);
            officers[officer.ServiceNumber - 1] = officer with { Active = qualifies };

            if (qualifies)
                strength++;
        }

        int required = RequiredStrength(officers);

        foreach (Crab officer in officers)
        {
            if (strength >= required)
                break;

            if (officer.Active)
                continue;

            officers[officer.ServiceNumber - 1] = officer with { Active = true };
            strength++;
        }

        ValidateService(officers, incumbent);
        return Appoint(officers, incumbent);
    }

    /// <summary>Activates the lowest reserve numbers until the requested crew fits. The list never shrinks.</summary>
    /// <param name="count">Required active capacity.</param>
    /// <param name="next">Independent uniform donor draw below the current strength.</param>
    /// <returns>The expanded Navy with seniority and administrative highs, or the unchanged snapshot.</returns>
    public Navy Mobilise(int count, Func<int, int> next)
    {
        ValidateNumber(count);

        if (count <= Strength)
            return this;

        Crab[] officers = (Crab[])_personnel.Clone();
        List<int> donors = new List<int>(_serviceNumbers);

        foreach (Crab reserve in officers)
        {
            if (reserve.Active)
                continue;

            int donor = donors[next(donors.Count)];
            long adjustment = Math.Max(0, checked(officers[donor - 1].Seniority - 1 - reserve.Expeditions));
            officers[reserve.ServiceNumber - 1] = reserve with { Active = true, Adjustment = adjustment };
            donors.Add(reserve.ServiceNumber);

            if (donors.Count == count)
                break;
        }

        return Appoint(officers, Incumbent);
    }

    internal Navy AssignName(Crab named, Func<int, int> next)
    {
        Navy updated = new Navy(this, named);
        return updated.Mobilise(RequiredStrength(updated._personnel), next);
    }

    internal CrabChange[] ChangesSince(Navy original)
    {
        List<CrabChange> changes = [];

        for (int i = 0; i < Size; i++)
            if (!ReferenceEquals(_personnel[i], original._personnel[i]))
                changes.Add(new CrabChange(original._personnel[i], _personnel[i]));

        return [.. changes];
    }

    // Maintain a floor, even after exceptional mobilisation or removal of a name.
    private static int RequiredStrength(Crab[] officers)
    {
        int named = officers
            .Count(crab => crab.Name.HasValue);

        return Math.Clamp(named + 100, MinimumStrength, Size);
    }

    // Only administrative changes pass through here. A genuine promotion must be compared with dispatch.
    private static Navy Appoint(Crab[] officers, int incumbent)
    {
        Navy appointed = Rank(officers, incumbent);

        for (int i = 0; i < appointed.Strength; i++)
        {
            int index = appointed._serviceNumbers[i] - 1;
            int grade = appointed._ranks.ForPosition(i + 1).Grade;

            if (grade > officers[index].CareerHigh)
                officers[index] = officers[index] with { CareerHigh = grade };
        }

        return appointed;
    }
}