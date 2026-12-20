namespace SylvanBot.Application.Features.Crabs;

/// <summary>A guild’s full roster and its seniority order at one point in time.</summary>
public sealed partial class Navy
{
    /// <summary>Permanent number of officers in each commissioned Navy.</summary>
    public const int Size = 5000;

    private readonly Crab[] _personnel;
    private readonly int[] _serviceNumbers;
    private readonly int[] _positions;

    private Navy(Crab[] personnel, int[] serviceNumbers)
    {
        _personnel = personnel;
        _serviceNumbers = serviceNumbers;
        _positions = new int[Size];

        for (var i = 0; i < Size; i++)
            _positions[serviceNumbers[i] - 1] = i + 1;
    }

    private Navy(Navy previous, Crab replacement)
    {
        _personnel = (Crab[])previous._personnel.Clone();
        _personnel[replacement.ServiceNumber - 1] = replacement;
        _serviceNumbers = previous._serviceNumbers;
        _positions = previous._positions;
    }

    /// <summary>The guild that owns the Navy.</summary>
    public ulong GuildId => _personnel[0].GuildId;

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
        var order = Enumerable.Range(start: 1, Size)
            .ToArray();

        Shuffle(order, Size, next);

        Crab[] personnel = new Crab[Size];

        for (var i = 0; i < Size; i++)
        {
            var number = order[i];
            personnel[number - 1] = new Crab(guildId, number, i + 1, CrabRank.ForPosition(i + 1).Grade);
        }

        return new Navy(personnel, order);
    }

    /// <summary>Validates stored officers and ranks them without electing a different incumbent.</summary>
    /// <param name="guildId">The guild that owns the Navy.</param>
    /// <param name="personnel">Exactly one complete permutation of service numbers and tie positions.</param>
    /// <param name="incumbent">Service number of the open tenure’s holder, who must share the highest expedition count.</param>
    /// <returns>The reconstructed Navy ordered by credit, incumbent priority at the maximum, then permanent precedence.</returns>
    public static Navy Reconstruct(ulong guildId, IEnumerable<Crab> personnel, int incumbent)
    {
        ValidateNumber(incumbent);
        Crab[] officers = new Crab[Size];
        var ties = new bool[Size];

        foreach (Crab crab in personnel)
        {
            ValidateNumber(crab.ServiceNumber);
            ValidateNumber(crab.TiePosition);

            if (crab.GuildId != guildId)
                throw new ArgumentException("Officer belongs to another guild.", nameof(personnel));

            if (officers[crab.ServiceNumber - 1] is not null || ties[crab.TiePosition - 1])
                throw new ArgumentException("Duplicate service number or tie position.", nameof(personnel));

            var incompleteName = crab.Name.HasValue != crab.NamedBy.HasValue || crab.Name.HasValue != crab.NamedAtUtc.HasValue;

            if (incompleteName)
                throw new ArgumentException("Name, namer, and naming time must be supplied together.", nameof(personnel));

            officers[crab.ServiceNumber - 1] = crab;
            ties[crab.TiePosition - 1] = true;
        }

        if (Array.IndexOf(officers, value: null) >= 0)
            throw new ArgumentException("Incomplete Navy.", nameof(personnel));

        Navy navy = Rank(officers, incumbent);

        if (navy.Incumbent != incumbent)
            throw new ArgumentException("The incumbent must share the highest expedition count.", nameof(incumbent));

        return navy;
    }

    /// <summary>Looks up a place in the current order of seniority.</summary>
    /// <param name="position">One-based place from 1 to 5,000.</param>
    /// <returns>Officer and rank in this snapshot.</returns>
    public RankedCrab AtPosition(int position)
    {
        ValidateNumber(position);
        return new RankedCrab(_personnel[_serviceNumbers[position - 1] - 1], position);
    }

    /// <summary>Looks up a permanent identity regardless of current seniority.</summary>
    /// <param name="number">Permanent service number from 1 to 5,000.</param>
    /// <returns>Officer and one-based position in this snapshot.</returns>
    public RankedCrab ByServiceNumber(int number)
    {
        ValidateNumber(number);
        return new RankedCrab(_personnel[number - 1], _positions[number - 1]);
    }

    private static void ValidateNumber(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, other: 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, Size);
    }

    private static Navy Rank(Crab[] officers, int incumbent)
    {
        var maximum = officers
            .Max(crab => crab.Expeditions);

        var order = officers
            .OrderByDescending(crab => crab.Expeditions)
            .ThenByDescending(crab => crab.Expeditions == maximum && crab.ServiceNumber == incumbent)
            .ThenBy(crab => crab.TiePosition)
            .Select(crab => crab.ServiceNumber)
            .ToArray();

        return new Navy(officers, order);
    }

    private static void Shuffle(int[] pool, int count, Func<int, int> next)
    {
        for (var i = 0; i < count && i < pool.Length - 1; i++)
        {
            var remaining = pool.Length - i;
            var offset = next(remaining);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, remaining);
            var selected = i + offset;
            (pool[i], pool[selected]) = (pool[selected], pool[i]);
        }
    }
}