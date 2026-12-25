namespace SylvanBot.Application.Features.Crabs;

/// <summary>A guild’s full roster and its seniority order at one point in time.</summary>
public sealed partial class Navy
{
    /// <summary>Permanent number of officers in each commissioned Navy.</summary>
    public const int Size = 5000;

    /// <summary>Size of the inaugural active list and lower limit on active strength.</summary>
    public const int MinimumStrength = 200;

    private readonly NavyRanks _ranks;
    private readonly Crab[] _personnel;
    private readonly int[] _serviceNumbers;
    private readonly int[] _positions;

    private Navy(Crab[] personnel, int[] serviceNumbers, NavyRanks ranks)
    {
        _ranks = ranks;
        _personnel = personnel;
        _serviceNumbers = serviceNumbers;
        _positions = new int[Size];

        for (int i = 0; i < Strength; i++)
            _positions[serviceNumbers[i] - 1] = i + 1;
    }

    private Navy(Navy previous, Crab replacement)
    {
        _personnel = (Crab[])previous._personnel.Clone();
        _personnel[replacement.ServiceNumber - 1] = replacement;
        _serviceNumbers = previous._serviceNumbers;
        _positions = previous._positions;
        _ranks = previous._ranks;
    }

    /// <summary>The guild that owns the Navy.</summary>
    public ulong GuildId => _personnel[0].GuildId;

    /// <summary>Officers currently ranked and eligible for expeditions.</summary>
    public int Strength => _serviceNumbers.Length;

    /// <summary>Service number occupying first place in this snapshot.</summary>
    public int Incumbent => _serviceNumbers[0];

    /// <summary>Complete roster indexed by service number minus one, independent of seniority.</summary>
    public ReadOnlySpan<Crab> Personnel => _personnel;

    /// <summary>Assigns permanent tie precedence by shuffling the full roster once.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="next">Uniform draw from zero up to the supplied exclusive bound.</param>
    /// <returns>A new Navy with initial grades recorded as career highs.</returns>
    public static Navy Commission(ulong guildId, Func<int, int> next)
    {
        int[] order = Enumerable.Range(start: 1, Size)
            .ToArray();

        Shuffle(order, Size, next);

        Crab[] personnel = new Crab[Size];

        for (int i = 0; i < Size; i++)
        {
            int number = order[i];
            personnel[number - 1] = new Crab(guildId, number, i + 1, CareerHigh: -1) { Active = number <= MinimumStrength };
        }

        return Appoint(personnel, incumbent: 0);
    }

    /// <summary>Validates stored officers and ranks them without electing a different incumbent.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="personnel">Exactly one complete permutation of service numbers and tie positions.</param>
    /// <param name="incumbent">Service number of the open tenure’s holder, who must share the highest seniority.</param>
    /// <returns>The reconstructed Navy ordered by credit, incumbent priority at the maximum, then permanent precedence.</returns>
    public static Navy Reconstruct(ulong guildId, IEnumerable<Crab> personnel, int incumbent)
    {
        ValidateNumber(incumbent);
        Crab[] officers = IndexOfficers(guildId, personnel);
        ValidateService(officers, incumbent);
        return Rank(officers, incumbent);
    }

    /// <summary>Looks up an active officer by one-based seniority.</summary>
    /// <param name="position">Place within the active list.</param>
    /// <returns>Officer and rank in this snapshot.</returns>
    public RankedCrab AtPosition(int position)
    {
        CrabRank rank = _ranks.ForPosition(position);
        return new RankedCrab(Find(_serviceNumbers[position - 1]), position, rank);
    }

    /// <summary>Looks up a permanent identity, including those in reserve.</summary>
    /// <param name="number">Permanent service number.</param>
    /// <returns>Officer without any assumption of current rank.</returns>
    public Crab Find(int number)
    {
        ValidateNumber(number);
        return _personnel[number - 1];
    }

    /// <summary>Finds a serving officer and their current position.</summary>
    /// <param name="number">Active officer's permanent service number.</param>
    /// <returns>Officer and rank in this snapshot.</returns>
    public RankedCrab ByServiceNumber(int number)
    {
        if (!Find(number).Active)
            throw new ArgumentException("A reservist has no active rank.", nameof(number));

        return AtPosition(_positions[number - 1]);
    }

    private static Crab[] IndexOfficers(ulong guildId, IEnumerable<Crab> personnel)
    {
        Crab[] officers = new Crab[Size];
        bool[] ties = new bool[Size];

        foreach (Crab crab in personnel)
        {
            ValidateNumber(crab.ServiceNumber);
            ValidateNumber(crab.TiePosition);

            if (crab.GuildId != guildId)
                throw new ArgumentException("Officer belongs to another guild.", nameof(personnel));

            if (officers[crab.ServiceNumber - 1] is not null || ties[crab.TiePosition - 1])
                throw new ArgumentException("Duplicate service number or tie position.", nameof(personnel));

            bool incompleteName = crab.Name.HasValue != crab.NamedBy.HasValue || crab.Name.HasValue != crab.NamedAtUtc.HasValue;

            if (incompleteName)
                throw new ArgumentException("Name, namer, and naming time must be supplied together.", nameof(personnel));

            officers[crab.ServiceNumber - 1] = crab;
            ties[crab.TiePosition - 1] = true;
        }

        if (Array.IndexOf(officers, value: null) >= 0)
            throw new ArgumentException("Incomplete Navy.", nameof(personnel));

        return officers;
    }

    private static void ValidateService(Crab[] officers, int incumbent)
    {
        Crab admiral = officers[incumbent - 1];

        bool overtaken = officers
            .Any(officer => officer.Seniority > admiral.Seniority);

        if (!admiral.Active || overtaken)
            throw new ArgumentException("The incumbent must be active and share the maximum seniority.", nameof(incumbent));

        bool invalidReserve = officers
            .Any(crab => !crab.Active && (crab.Name.HasValue || crab.Adjustment != 0));

        if (invalidReserve)
            throw new ArgumentException("Reservists must be unnamed and have no adjustment.", nameof(officers));

        bool negativeCredit = officers
            .Any(crab => crab.Adjustment < 0 || crab.Expeditions < 0);

        if (negativeCredit)
            throw new ArgumentException("Negative service credit.", nameof(officers));

        int strength = officers
            .Count(crab => crab.Active);

        if (strength < RequiredStrength(officers))
            throw new ArgumentException("Active Navy below establishment.", nameof(officers));
    }

    private static void ValidateNumber(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, other: 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, Size);
    }

    private static Navy Rank(Crab[] officers, int incumbent, NavyRanks? ranks = null)
    {
        long maximum = officers
            .Max(crab => crab.Seniority);

        int[] order = officers
            .Where(crab => crab.Active)
            .OrderByDescending(crab => crab.Seniority)
            .ThenByDescending(crab => crab.Seniority == maximum && crab.ServiceNumber == incumbent)
            .ThenBy(crab => crab.TiePosition)
            .Select(crab => crab.ServiceNumber)
            .ToArray();

        return new Navy(officers, order, ranks ?? new NavyRanks(order.Length));
    }

    private static void Shuffle(int[] pool, int count, Func<int, int> next)
    {
        for (int i = 0; i < count && i < pool.Length - 1; i++)
        {
            int remaining = pool.Length - i;
            int offset = next(remaining);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, remaining);
            int selected = i + offset;
            (pool[i], pool[selected]) = (pool[selected], pool[i]);
        }
    }
}