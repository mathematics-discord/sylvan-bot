using Discord.WebSocket;
using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

// Use the same account username throughout a rendering pass.
internal sealed class CrabBoardMembers(Func<ulong, string?> lookup)
{
    private const int MaxUsernameLength = 32;
    internal const int MaxLabelWidth = MaxUsernameLength + 2; // Includes both backticks.
    private readonly Dictionary<ulong, string> _labels = [];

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
        if (_labels.TryGetValue(id, out var label))
            return label;

        label = Profile(id, lookup(id));
        _labels.Add(id, label);

        return label;
    }

    internal static string Profile(ulong id, string? username)
    {
        var usable = !string.IsNullOrWhiteSpace(username)
            && username.Length <= MaxUsernameLength
            && username
                .All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.');

        var label = usable ? username : $"User {id}";
        return $"`{label}`";
    }

    internal string Namer(ulong id) => id == Proclamation.Sylvan ? "Astrea" : Profile(id);
}