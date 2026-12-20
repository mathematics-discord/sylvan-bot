namespace SylvanBot.Application.Features.Crabs;

/// <summary>Effect of a scored call on the player’s personal best.</summary>
public enum RecordChange
{
    /// <summary>First accepted call, recorded without announcing an improvement.</summary>
    Baseline,

    /// <summary>This score strictly beats the previous record.</summary>
    Improved,

    /// <summary>The earlier record stands, including an exact tie.</summary>
    Unchanged,
}