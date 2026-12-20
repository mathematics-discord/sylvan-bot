namespace SylvanBot.Application.Features.Crabs;

public sealed record Promotion(RankedCrab Before, RankedCrab After)
{
    public bool IsNewHigh => After.Rank.Grade > Before.Crab.CareerHigh;
}
