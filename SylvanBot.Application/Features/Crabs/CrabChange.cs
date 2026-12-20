namespace SylvanBot.Application.Features.Crabs;

/// <summary>The two versions EF needs to write an officer’s changed fields.</summary>
/// <param name="Original">Officer at dispatch.</param>
/// <param name="Final">Officer after credit and career-high updates.</param>
public sealed record CrabChange(Crab Original, Crab Final);