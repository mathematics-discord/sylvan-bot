using System.Globalization;
using Discord.WebSocket;
using SylvanBot.Application.Features.Crabs;
using static System.FormattableString;

namespace SylvanBot.Features.Crabs;

// One cache per rendering pass. Only the account username belongs in a Discord profile link.
internal sealed class CrabBoardMembers(Func<ulong, string?> lookup)
{
    private readonly Dictionary<ulong, string> _links = [];

    internal CrabBoardMembers(CrabBoards boards, Func<ulong, string?> lookup) : this(lookup)
    {
        // Resolve both Register halves before deciding whether to retain a warm board.
        foreach (CrabBoards.Standing player in boards.Players)
            Profile(player.UserId);
    }

    internal bool Loading { get; private init; }

    internal static CrabBoardMembers FromSocket(DiscordSocketClient client, ulong guild, CrabBoards? boards = null)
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

        return boards is null
            ? new CrabBoardMembers(Username)
            : new CrabBoardMembers(boards, Username) { Loading = loading };
    }

    internal string Profile(ulong id)
    {
        if (_links.TryGetValue(id, out var link))
            return link;

        link = Profile(id, lookup(id));
        _links.Add(id, link);

        return link;
    }

    internal static string Profile(ulong id, string? username)
    {
        // No markdown escaping inside the code span. An invalid or unavailable label still links to the right account.
        var usable = !string.IsNullOrWhiteSpace(username)
            && username.Length <= 32
            && username
                .All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.');

        var label = usable ? username : $"User {id}";
        return $"[`{label}`](<https://discord.com/users/{id}>)";
    }

    internal string Namer(ulong id) => id == Proclamation.Sylvan ? "Astrea" : Profile(id);
}