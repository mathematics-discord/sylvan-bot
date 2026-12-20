using static SylvanBot.Application.Features.Crabs.NavyResult;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class Navy
{
    private static readonly double ContinueProbability = Math.Pow(x: 420, -1.0 / 67);

    /// <summary>Checks cooldown, draws a size, and samples a distinct crew without modifying this snapshot.</summary>
    /// <param name="call">Caller and score history at the effective instant.</param>
    /// <param name="nextDouble">Independent draws from zero inclusive to one exclusive.</param>
    /// <param name="next">Uniform integer draws below each supplied exclusive bound.</param>
    /// <returns>Cooldown or the inspection or voyage with its resulting Navy. No records are written.</returns>
    public NavyResult Call(NavyCall call, Func<double> nextDouble, Func<int, int> next)
    {
        if (call.CheckCooldown().TryGet(out Cooldown? cooldown))
            return cooldown;

        return DrawEligibleCrew(call, nextDouble, next);
    }

    /// <summary>Resolves a fixed crew under the same eligibility and credit rules as a random call.</summary>
    /// <param name="call">Caller and score history at the effective instant.</param>
    /// <param name="serviceNumbers">Distinct valid officers, excluding the incumbent below Fleet size.</param>
    /// <returns>Cooldown or the scored result and resulting Navy.</returns>
    public NavyResult Resolve(NavyCall call, ReadOnlySpan<int> serviceNumbers)
    {
        if (call.CheckCooldown().TryGet(out Cooldown? cooldown))
            return cooldown;

        ValidateNumber(serviceNumbers.Length);
        var seen = new bool[Size];

        foreach (var number in serviceNumbers)
        {
            ValidateNumber(number);

            if (seen[number - 1])
                throw new ArgumentException("An officer cannot sail twice.", nameof(serviceNumbers));

            if (serviceNumbers.Length < 41 && number == Incumbent)
                throw new ArgumentException("Only a Fleet or Armada may include the incumbent.", nameof(serviceNumbers));

            seen[number - 1] = true;
        }

        return DispatchCrew(call, serviceNumbers);
    }

    internal NavyResult DrawEligibleCrew(NavyCall call, Func<double> nextDouble, Func<int, int> next)
    {
        var count = 1;

        while (count < Size)
        {
            var draw = nextDouble();

            if (draw is not (>= 0 and < 1))
                throw new ArgumentOutOfRangeException(nameof(nextDouble));

            if (draw >= ContinueProbability)
                break;

            count++;
        }

        // Position one is the incumbent. Never shuffle the Navy's own list.
        var pool = count < 41 ? _serviceNumbers[1..] : (int[])_serviceNumbers.Clone();

        if (count < Size)
            Shuffle(pool, count, next);

        return DispatchCrew(call, pool.AsSpan(start: 0, count));
    }

    private NavyResult DispatchCrew(NavyCall call, ReadOnlySpan<int> numbers)
    {
        RankedCrab[] crew = new RankedCrab[numbers.Length];

        for (var i = 0; i < numbers.Length; i++)
            crew[i] = ByServiceNumber(numbers[i]);

        DateTimeOffset now = call.NowUtc.ToUniversalTime();

        if (crew.Length == 1)
        {
            Crab original = crew[0].Crab;

            Crab inspected = original with
            {
                Inspections = checked(original.Inspections + 1), FirstSeenUtc = original.FirstSeenUtc.HasValue ? original.FirstSeenUtc : now,
            };

            return new Inspection(call.Score(crew), crew[0], new CrabChange(original, inspected), new Navy(this, inspected));
        }

        RankedCrab commander = crew
            .MinBy(member => member.Position)!;

        Formation formation = crew.Length switch
        {
            <= 10 => Formation.Ship,
            <= 20 => Formation.Squadron,
            <= 30 => Formation.TaskGroup,
            <= 40 => Formation.Flotilla,
            <= 66 => Formation.Fleet,
            _ => Formation.Armada,
        };

        RankedCrab[] manifest = crew
            .OrderByDescending(member => member.Rank.Grade)
            .ThenByDescending(member => member.Crab.Name.HasValue)
            .ThenBy(member => member.Crab.Name.ValueOrDefault, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(member => member.Crab.ServiceNumber)
            .ToArray();

        Dispatch dispatch = call.Score(manifest);
        Navy credited = Credit(crew, commander, formation, now);
        (CrabChange[] changes, Promotion[] register, Honour[] honours) = ApplyPromotions(credited, now);
        return new Expedition(dispatch, formation, commander, manifest, changes, register, honours, credited);
    }

    private Navy Credit(RankedCrab[] crew, RankedCrab commander, Formation formation, DateTimeOffset now)
    {
        Crab[] officers = (Crab[])_personnel.Clone();

        foreach (RankedCrab member in crew)
        {
            Crab crab = member.Crab;

            officers[crab.ServiceNumber - 1] = crab with
            {
                FirstSeenUtc = crab.FirstSeenUtc.HasValue ? crab.FirstSeenUtc : now,
                Expeditions = checked(crab.Expeditions + 1),
                LargestForce = Math.Max(crab.LargestForce, crew.Length),
            };
        }

        var index = commander.Crab.ServiceNumber - 1;
        Crab leader = officers[index];
        var grandFleet = commander.Position == 1 && formation == Formation.Fleet;
        var grandArmada = commander.Position == 1 && formation == Formation.Armada;

        officers[index] = leader with
        {
            Commands = checked(leader.Commands + 1),
            GrandFleetCommands = checked(leader.GrandFleetCommands + (grandFleet ? 1 : 0)),
            GrandArmadaCommands = checked(leader.GrandArmadaCommands + (grandArmada ? 1 : 0)),
        };

        return Rank(officers, Incumbent);
    }

    private (CrabChange[] Changes, Promotion[] Register, Honour[] Honours) ApplyPromotions(Navy credited, DateTimeOffset now)
    {
        List<CrabChange> changes = [];
        List<Promotion> register = [];
        List<Honour> honours = [];

        if (credited.Incumbent != Incumbent)
            honours.Add(new Honour.Succession(AtPosition(1), ByServiceNumber(credited.Incumbent), now));

        // Loss of incumbent precedence can promote an absentee. Visit the whole new list in seniority order.
        for (var position = 1; position <= Size; position++)
        {
            var index = credited._serviceNumbers[position - 1] - 1;
            Crab original = _personnel[index];
            Crab final = credited._personnel[index];
            var grade = CrabRank.ForPosition(position).Grade;

            if (grade > original.CareerHigh)
            {
                final = final with { CareerHigh = grade };
                credited._personnel[index] = final;
            }

            if (final != original)
                changes.Add(new CrabChange(original, final));

            var namedPromotion = position > 1 && original.Name.HasValue && grade > CrabRank.ForPosition(_positions[index]).Grade;

            if (!namedPromotion)
                continue;

            Promotion promotion = new Promotion(ByServiceNumber(original.ServiceNumber), credited.AtPosition(position));
            register.Add(promotion);

            if (grade >= 3 && promotion.IsNewHigh)
                honours.Add(promotion);
        }

        return ([.. changes], [.. register], [.. honours]);
    }
}