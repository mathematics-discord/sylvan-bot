using static SylvanBot.Application.Features.Crabs.NavyResult;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class Navy
{
    private static readonly double ContinueProbability = Math.Pow(x: 420, -1.0 / 67);

    /// <summary>Checks cooldown, draws a size, and samples a distinct crew without modifying this snapshot.</summary>
    /// <param name="call">Caller and score history at the effective instant.</param>
    /// <param name="nextDouble">Independent draws from zero inclusive to one exclusive.</param>
    /// <param name="next">Uniform integer draws below each supplied exclusive bound.</param>
    /// <param name="ct">Cancels reference sampling before credit.</param>
    /// <returns>Cooldown or the inspection or voyage with its resulting Navy. No records are written.</returns>
    public NavyResult Call(NavyCall call, Func<double> nextDouble, Func<int, int> next, CancellationToken ct = default)
    {
        if (call.CheckCooldown().TryGet(out Cooldown? cooldown))
            return cooldown;

        return DrawEligibleCrew(call, nextDouble, next, ct);
    }

    /// <summary>Resolves a fixed crew under the same eligibility and credit rules as a random call.</summary>
    /// <param name="call">Caller and score history at the effective instant.</param>
    /// <param name="serviceNumbers">Distinct active officers, excluding the incumbent on inspections.</param>
    /// <returns>Cooldown or the scored result and resulting Navy.</returns>
    public NavyResult Resolve(NavyCall call, ReadOnlySpan<int> serviceNumbers)
    {
        if (call.CheckCooldown().TryGet(out Cooldown? cooldown))
            return cooldown;

        ValidateNumber(serviceNumbers.Length);
        bool[] seen = new bool[Size];

        foreach (int number in serviceNumbers)
        {
            ValidateNumber(number);

            if (seen[number - 1])
                throw new ArgumentException("An officer cannot sail twice.", nameof(serviceNumbers));

            if (serviceNumbers.Length == 1 && number == Incumbent)
                throw new ArgumentException("The incumbent cannot be inspected.", nameof(serviceNumbers));

            seen[number - 1] = true;
        }

        if (serviceNumbers.Length > 1)
            return Sail(call, serviceNumbers, this, CancellationToken.None);

        RankedCrab inspected = ByServiceNumber(serviceNumbers[0]);
        bool offer = Available(inspected.Crab, call.NowUtc) && CanName(call.SummonerId);
        return Inspect(call, inspected, offer);
    }

    internal NavyResult DrawEligibleCrew(NavyCall call, Func<double> nextDouble, Func<int, int> next, CancellationToken ct)
    {
        int count = DrawCount(nextDouble);

        if (count == 1)
            return InspectNext(call, next);

        Navy dispatch = Mobilise(count, next);
        int[] pool = (int[])dispatch._serviceNumbers.Clone();

        if (count < dispatch.Strength)
            Shuffle(pool, count, next);

        return dispatch.Sail(call, pool.AsSpan(start: 0, count), this, ct);
    }

    private static int DrawCount(Func<double> nextDouble)
    {
        int count = 1;

        while (count < Size)
        {
            double draw = nextDouble();

            if (draw is not (>= 0 and < 1))
                throw new ArgumentOutOfRangeException(nameof(nextDouble));

            if (draw >= ContinueProbability)
                break;

            count++;
        }

        return count;
    }

    private static Crab RecordGrandCommand(Crab leader, Formation formation) =>
        formation switch
        {
            Formation.Ship => leader with { GrandShipCommands = checked(leader.GrandShipCommands + 1) },
            Formation.Squadron => leader with { GrandSquadronCommands = checked(leader.GrandSquadronCommands + 1) },
            Formation.TaskGroup => leader with { GrandTaskGroupCommands = checked(leader.GrandTaskGroupCommands + 1) },
            Formation.Flotilla => leader with { GrandFlotillaCommands = checked(leader.GrandFlotillaCommands + 1) },
            Formation.Fleet => leader with { GrandFleetCommands = checked(leader.GrandFleetCommands + 1) },
            Formation.Armada => leader with { GrandArmadaCommands = checked(leader.GrandArmadaCommands + 1) },
            _ => throw new ArgumentOutOfRangeException(nameof(formation)),
        };

    private Expedition Sail(NavyCall call, ReadOnlySpan<int> numbers, Navy original, CancellationToken ct)
    {
        RankedCrab[] crew = new RankedCrab[numbers.Length];

        for (int i = 0; i < numbers.Length; i++)
            crew[i] = ByServiceNumber(numbers[i]);

        DateTimeOffset now = call.NowUtc.ToUniversalTime();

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

        Dispatch dispatch = call.Score(manifest, _ranks, ct);
        Navy credited = Credit(crew, commander, formation, now);
        (Promotion[] register, Honour[] honours) = ApplyPromotions(credited, now);

        // Compare with the pre-mobilisation roster so each officer is saved only once.
        return new Expedition(dispatch, formation, commander, manifest, credited.ChangesSince(original), register, honours, credited);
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

        int index = commander.Crab.ServiceNumber - 1;
        Crab leader = officers[index];
        leader = leader with { Commands = checked(leader.Commands + 1) };
        officers[index] = commander.Position == 1 ? RecordGrandCommand(leader, formation) : leader;
        return Rank(officers, Incumbent, _ranks);
    }

    private (Promotion[] Register, Honour[] Honours) ApplyPromotions(Navy credited, DateTimeOffset now)
    {
        List<Promotion> register = [];
        List<Honour> honours = [];

        if (credited.Incumbent != Incumbent)
            honours.Add(new Honour.Succession(AtPosition(1), ByServiceNumber(credited.Incumbent), now));

        // Loss of incumbent precedence can promote an absentee. Visit the whole new list in seniority order.
        for (int position = 1; position <= Strength; position++)
        {
            int index = credited._serviceNumbers[position - 1] - 1;
            Crab original = _personnel[index];
            Crab final = credited._personnel[index];
            int grade = _ranks.ForPosition(position).Grade;

            if (grade > original.CareerHigh)
                credited._personnel[index] = final with { CareerHigh = grade };

            bool namedPromotion = position > 1 && original.Name.HasValue && grade > _ranks.ForPosition(_positions[index]).Grade;

            if (!namedPromotion)
                continue;

            Promotion promotion = new Promotion(ByServiceNumber(original.ServiceNumber), credited.AtPosition(position));
            register.Add(promotion);

            if (grade >= 3 && promotion.IsNewHigh)
                honours.Add(promotion);
        }

        return ([.. register], [.. honours]);
    }
}