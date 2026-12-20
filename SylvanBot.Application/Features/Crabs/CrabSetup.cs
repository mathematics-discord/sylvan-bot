namespace SylvanBot.Application.Features.Crabs;

/// <summary>Outcome of choosing the two Navy channels.</summary>
public enum CrabSetup
{
    /// <summary>Both channel IDs are durable. The worker still has to publish the boards.</summary>
    Configured,

    /// <summary>Both destinations refer to one channel. Nothing was changed.</summary>
    SameChannel,
}