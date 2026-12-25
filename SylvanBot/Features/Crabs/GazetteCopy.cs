using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

internal static class GazetteCopy
{
    private static readonly string[][] Citations =
    [
        [],
        [
            "The bow and stern will be distinguished without assistance.",
            "Permission to consult the chart is extended to both sides of the page.",
            "A second pair of dividers will be issued on production of the first.",
        ],
        [
            "The watch may now be entrusted to the officer of the watch.",
            "The junior watch will report at four bells. The bell will be provided.",
            "Responsibility for the ship’s keys passes with the rank. The key to the key cupboard is excepted.",
        ],
        [
            "An additional stripe is authorised. No additional sleeve is contemplated.",
            "The wardroom will observe the new order of precedence from luncheon onwards.",
            "Instructions formerly received in duplicate may now be issued in triplicate.",
        ],
        [
            "The power to convene a court of inquiry includes the duty to find a room for it.",
            "A separate cabin is authorised wherever a separate cabin exists.",
            "The ship’s company will take its orders accordingly. The ship’s cat is to be informed in person.",
        ],
        [
            "The question of vessels will be considered separately.",
            "The senior chair in the wardroom is to be vacated on sight.",
            "The honour of being last to leave the ship carries no right to choose the ship.",
        ],
        [
            "A broad pennant shall be broken at the main. Its breadth is laid down in the regulations.",
            "The squadron will form line ahead in the order prescribed by the new command.",
            "The privilege of a distinguishing pennant is granted for so long as it can be distinguished.",
        ],
        [
            "The appropriate salute will be fired on receipt of these orders. No reply is required in writing.",
            "The flag of rank shall be hoisted at the mizzen and entered in the log.",
            "Ships in company will acknowledge the flag in order of seniority.",
        ],
        [
            "The van is entrusted to the newly appointed command. The line will conform to its movements.",
            "The Fleet shall pay the honours due to the flag at the fore.",
            "The warrant shall be read at the mainmast in the presence of the assembled company.",
        ],
        [
            "By order of the Board, all ships in commission shall dress overall at colours.",
            "The flag at the main shall be saluted by every ship within sight of it.",
            "The Lords Commissioners direct that this order be read on the quarterdeck of every ship in commission.",
        ],
    ];

    internal static string Citation(GazetteIssue issue, int grade) => Citations[grade][(issue.Copy + grade) % 3];

    internal static string Appointments(GazetteIssue issue, int grade, string[] officers)
    {
        string title = CrabRank.ForGrade(grade).Title;

        string names = officers.Length switch
        {
            1 => officers[0],
            2 => $"{officers[0]} and {officers[1]}",
            _ => $"{string.Join(", ", officers, startIndex: 0, officers.Length - 1)}, and {officers[^1]}",
        };

        string verb = officers.Length == 1 ? "is" : "are";
        string citation = Citation(issue, grade);
        return $"{names} {verb} promoted to the rank of {title}. {citation}";
    }

    internal static string LegacySuccession(GazetteIssue issue, int count) => (issue.Copy, count) switch
    {
        (0, 1) => "The transfer of the seal is to be entered in the minutes.",
        (1, 1) => "The Fleet will take its orders from the new flag.",
        (_, 1) => "All standing orders remain in force until countermanded.",
        (0, _) => "The Admiralty confirms that its succession arrangements have been extensively tested.",
        (1, _) => "The order of signatures in the visitors’ book is no longer to be taken as evidence of command.",
        _ => "The flag lieutenant will remain by the halyards until relieved.",
    };
}