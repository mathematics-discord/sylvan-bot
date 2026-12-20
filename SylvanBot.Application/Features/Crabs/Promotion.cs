namespace SylvanBot.Application.Features.Crabs;

/// <summary>A named officer’s ordinary increase in grade.</summary>
/// <param name="Before">Officer and rank at dispatch.</param>
/// <param name="After">Officer and rank after credit.</param>
public sealed record Promotion(RankedCrab Before, RankedCrab After)
{
    /// <summary>Whether the attained grade exceeds every grade previously held.</summary>
    public bool IsNewHigh => After.Rank.Grade > Before.Crab.CareerHigh;
}