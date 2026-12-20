namespace SylvanBot.Features.Automod;

/// <summary>Result of a single enforcement decision shared by messages and naming submissions.</summary>
public enum AutomodOutcome
{
    /// <summary>Discord acknowledged the requested penalty.</summary>
    Applied,

    /// <summary>An existing restriction already covers the request.</summary>
    Covered,

    /// <summary>Enforcement was skipped because a prerequisite was unavailable.</summary>
    Skipped,

    /// <summary>The operation failed before application or Discord rejected it.</summary>
    Failed,

    /// <summary>Delivery could not be confirmed. Check status and audit evidence before intervening.</summary>
    Uncertain,
}