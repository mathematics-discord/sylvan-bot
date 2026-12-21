namespace SylvanBot.Application.Features.Crabs;

/// <summary>Frozen facts for the current or pending issue. No Discord display text or mutable roster is retained.</summary>
/// <param name="Issue">Stable number, date, edition, and exact UTC bounds.</param>
/// <param name="Proceedings">One ordered account of the entire interval.</param>
/// <param name="Founder">Commissioning holder, only for the First Issue.</param>
/// <param name="WatchGrade">Closing grade of the Officer of the Watch, if appointed.</param>
/// <param name="Totals">Closing counters used as the baseline for the following issue.</param>
/// <param name="Period">Difference from the previous close, or all service since commissioning.</param>
/// <param name="Pages">Stable page breaks and notification assignments, set before any sends.</param>
public sealed record GazettePaper(
    GazetteIssue Issue,
    GazetteDay Proceedings,
    int? Founder,
    int? WatchGrade,
    GazetteClose.Figures Totals,
    GazetteClose.Figures Period,
    GazettePaper.Page[] Pages)
{
    /// <summary>A range of whole newspaper entries and its intended first-send recipients.</summary>
    /// <param name="End">Exclusive entry index, counting from the beginning of the issue.</param>
    /// <param name="Credits">Human namers assigned to this part, unique across the entire paper.</param>
    public sealed record Page(int End, Credit[] Credits);

    /// <summary>Identifies the one credit that may notify a particular namer.</summary>
    /// <param name="Entry">Zero-based entry index across the issue.</param>
    /// <param name="User">Account credited at reservation, subject to a fresh revision check on delivery.</param>
    public sealed record Credit(int Entry, ulong User);
}
