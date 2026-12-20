using System.Globalization;
using System.Text;
using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

// Resolve account usernames once per pass. Nicknames and global display names can break Discord links.
internal sealed class CrabBoardMembers(CrabBoards boards, Func<ulong, string?> lookup)
{
    private readonly Dictionary<ulong, string> _names = Resolve(boards, lookup);

    internal bool Loading { get; private init; }

    internal static CrabBoardMembers FromSocket(CrabBoards boards, DiscordSocketClient client, ulong guild)
    {
        SocketGuild? server = client.GetGuild(guild);
        var loading = false;

        string? Username(ulong id)
        {
            SocketGuildUser? member = server?.GetUser(id);

            if (member is null && server?.HasAllMembers != true)
                loading = true;

            return member?.Username ?? client.GetUser(id)?.Username;
        }

        return new CrabBoardMembers(boards, Username) { Loading = loading };
    }

    private static Dictionary<ulong, string> Resolve(CrabBoards boards, Func<ulong, string?> lookup)
    {
        HashSet<ulong> ids = [];

        foreach (CrabBoards.Standing player in boards.Players)
            ids.Add(player.UserId);

        foreach (RankedCrab officer in boards.Seniority)
            AddNamer(officer.Crab);

        AddNamer(boards.Command.Holder);

        if (boards.Command.Watch.TryGet(out CrabBoards.Watch? watch))
            AddNamer(watch.Officer.Crab);

        return ids
            .ToDictionary(id => id, id => Clean(lookup(id)) is { Length: > 0 } name ? name : FormattableString.Invariant($"User {id}"));

        void AddNamer(Crab crab)
        {
            if (crab.NamedBy.TryGet(out var user))
                ids.Add(user);
        }
    }

    // Budget names before links. Always disambiguate across both halves, including after shortening.
    internal string Fit(Func<Layout, string> render)
    {
        foreach (var width in new[] { int.MaxValue, 64, 32, 28, 24, 20, 16, 12, 8 })
        {
            Layout layout = new Layout(_names, width);
            var plain = render(layout);

            if (plain.Length > CrabBoardText.Limit)
                continue;

            layout.LinkBudget = CrabBoardText.Limit - plain.Length;
            return render(layout);
        }

        throw new InvalidDataException("The required board rows exceed the text budget.");
    }

    private static string Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";

        StringBuilder text = new StringBuilder();

        foreach (var ch in name)
        {
            if (char.IsWhiteSpace(ch))
                text.Append(' ');
            else if (ch == '\u200D' || char.GetUnicodeCategory(ch) is not (UnicodeCategory.Format or UnicodeCategory.Control))
                text.Append(ch);
        }

        var value = text.ToString()
            .Normalize()
            .Trim();

        if (value.Trim('\u200D', '\uFE0F').Length == 0)
            return "";

        // Reserve the suffix delimiters for disambiguation. Neutralise mentions, timestamps and auto-links.
        return value
            .Replace('‹', '〈')
            .Replace('›', '〉')
            .Replace('<', '＜')
            .Replace('>', '＞')
            .Replace('@', '＠')
            .Replace(':', '：');
    }

    internal sealed class Layout
    {
        private readonly Dictionary<ulong, string> _labels;
        private readonly int _width;

        internal Layout(Dictionary<ulong, string> names, int width)
        {
            _width = width;
            _labels = names
                .ToDictionary(row => row.Key, row => Escape(row.Value, width, row.Key));

            var duplicates = _labels.Keys
                .GroupBy(id => _labels[id], StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .ToArray();

            foreach (var group in duplicates)
            {
                Dictionary<ulong, int> occurrences = [];

                foreach (var id in group.Order())
                {
                    var suffix = id % 10000;
                    var ordinal = occurrences.GetValueOrDefault(suffix) + 1;
                    occurrences[suffix] = ordinal;
                    var tie = ordinal > 1 ? FormattableString.Invariant($"·{ordinal}") : "";
                    _labels[id] += FormattableString.Invariant($" ‹{suffix:D4}{tie}›");
                }
            }
        }

        internal bool Compact => _width != int.MaxValue;
        internal int LinkBudget { get; set; }

        internal string Member(ulong id)
        {
            var label = _labels[id];
            var link = FormattableString.Invariant($"[{label}](https://discord.com/users/{id})");
            // Keep the real dots in profile links. In plain text prevent website-like usernames from auto-linking.
            var plain = label.Replace(".", @"\.", StringComparison.Ordinal);
            var cost = link.Length - plain.Length;

            if (cost > LinkBudget)
                return plain;

            LinkBudget -= cost;
            return link;
        }

        // Crab names are restricted to single-byte letters, spaces and hyphens.
        internal string Officer(Crab crab)
        {
            var number = $"Nº {crab.ServiceNumber:D4}";

            if (!crab.Name.TryGet(out var name))
                return number;

            if (name.Length > _width)
                name = name[..(_width - 1)] + "…";

            return $"{name} ({number})";
        }

        private static string Escape(string name, int width, ulong id)
        {
            StringBuilder label = new StringBuilder();
            TextElementEnumerator letters = StringInfo.GetTextElementEnumerator(name);

            while (letters.MoveNext())
            {
                var start = label.Length;

                foreach (var ch in letters.GetTextElement())
                {
                    if ("\\*_~|[]()#\u0060".Contains(ch))
                        label.Append('\\');

                    label.Append(ch);
                }

                if (label.Length <= width)
                    continue;

                if (start == 0)
                    return FormattableString.Invariant($"User{id % 10000:D4}");

                label.Length = start;
                label.Append('…');
                break;
            }

            return label.ToString();
        }
    }
}
