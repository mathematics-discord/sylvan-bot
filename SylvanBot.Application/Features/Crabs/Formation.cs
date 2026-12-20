namespace SylvanBot.Application.Features.Crabs;

/// <summary>Expedition size category, independent of who commands.</summary>
public enum Formation
{
    /// <summary>Two to ten officers.</summary>
    Ship,

    /// <summary>Eleven to twenty officers.</summary>
    Squadron,

    /// <summary>Twenty-one to thirty officers.</summary>
    TaskGroup,

    /// <summary>Thirty-one to forty officers.</summary>
    Flotilla,

    /// <summary>Forty-one to sixty-six officers, eligible for the incumbent.</summary>
    Fleet,

    /// <summary>Sixty-seven or more officers, including the full Navy.</summary>
    Armada,
}