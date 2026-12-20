namespace SylvanBot.Application.Features.Crabs;

public sealed partial class Navy
{
    public const int Size = 5000;

    private readonly Crab[] _personnel;
    private readonly int[] _serviceNumbers;
    private readonly int[] _positions;

    // The arrays are zero-based. Service numbers, positions, and tie positions start at one.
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

    public ulong GuildId => _personnel[0].GuildId;
    public int Incumbent => _serviceNumbers[0];
    public ReadOnlySpan<Crab> Personnel => _personnel;

    /// <summary>Assign permanent tie positions using draws from zero up to the supplied exclusive bound.</summary>
    public static Navy Commission(ulong guildId, Func<int, int> next)
    {
        int[] order = Enumerable.Range(1, Size)
            .ToArray();
        Shuffle(order, Size, next);

        Crab[] personnel = new Crab[Size];
        for (var i = 0; i < Size; i++)
        {
            var number = order[i];
            personnel[number - 1] = new Crab(guildId, number, i + 1, CrabRank.At(i + 1).Grade);
        }

        return new Navy(personnel, order);
    }

    public static Navy Reconstruct(ulong guildId, IEnumerable<Crab> personnel, int incumbent)
    {
        ValidateNumber(incumbent);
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

            var incompleteName = crab.Name.HasValue != crab.NamedBy.HasValue || crab.Name.HasValue != crab.NamedAtUtc.HasValue;
            if (incompleteName)
                throw new ArgumentException("Name, namer, and naming time must be supplied together.", nameof(personnel));

            officers[crab.ServiceNumber - 1] = crab;
            ties[crab.TiePosition - 1] = true;
        }

        if (Array.IndexOf(officers, null) >= 0)
            throw new ArgumentException("Incomplete Navy.", nameof(personnel));

        return Rank(officers, incumbent);
    }

    public RankedCrab AtPosition(int position)
    {
        ValidateNumber(position);
        return new RankedCrab(_personnel[_serviceNumbers[position - 1] - 1], position);
    }

    public RankedCrab ByServiceNumber(int number)
    {
        ValidateNumber(number);
        return new RankedCrab(_personnel[number - 1], _positions[number - 1]);
    }

    private static void ValidateNumber(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, Size);
    }

    private static Navy Rank(Crab[] officers, int incumbent)
    {
        var maximum = officers
            .Max(crab => crab.Expeditions);
        int[] order = officers
            .OrderByDescending(crab => crab.Expeditions)
            .ThenByDescending(crab => crab.Expeditions == maximum && crab.ServiceNumber == incumbent)
            .ThenBy(crab => crab.TiePosition)
            .Select(crab => crab.ServiceNumber)
            .ToArray();

        return new Navy(officers, order);
    }

    // Partial Fisher-Yates. Each draw is uniform in [0, remaining).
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
