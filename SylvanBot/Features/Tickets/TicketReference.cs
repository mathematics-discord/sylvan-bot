using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Features.Tickets;

public union TicketReference(long, TicketMessage)
{
    public static TicketMessage ParseMessageLink(string value, ulong guildId) =>
        TryParseMessageLink(value, guildId, out TicketMessage? message)
            ? message
            : throw new BotCommandException("Provide a Discord message link in this server.");

    public static ulong ParseUser(string value)
    {
        string digits = value.Trim();

        if (digits.StartsWith("<@", StringComparison.Ordinal) && digits.EndsWith('>'))
            digits = digits[2..^1].TrimStart('!');

        if (ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) && id != 0)
            return id;

        throw new BotCommandException("Provide a user mention or a nonzero Discord user ID.");
    }

    internal static bool TryParseMessageLink(string value, ulong guildId, [NotNullWhen(true)] out TicketMessage? message)
    {
        message = null;
        string normalized = value.Trim();

        if (Uri.TryCreate(normalized, UriKind.Absolute, out Uri? uri))
        {
            bool validHost = uri.Host is "discord.com"
                or "discordapp.com"
                or "www.discord.com"
                or "ptb.discord.com"
                or "canary.discord.com";

            string[] parts = uri.AbsolutePath.Split(separator: '/', StringSplitOptions.RemoveEmptyEntries);

            bool validLink = validHost
                && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
                && parts.Length == 4
                && string.Equals(parts[0], "channels", StringComparison.Ordinal)
                && ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ulong linkGuild)
                && linkGuild == guildId;

            if (validLink)
            {
                bool channelValid = ulong.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out ulong channelId);
                bool messageValid = ulong.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out ulong msgId);
                bool validMessage = channelValid && messageValid && channelId != 0 && msgId != 0;

                if (validMessage)
                {
                    message = new TicketMessage(channelId, msgId);
                    return true;
                }
            }
        }

        return false;
    }

    internal IQueryable<Ticket> InGuild(BotDbContext db, ulong guildId)
    {
        IQueryable<Ticket> tickets = db.Tickets
            .Where(ticket => ticket.GuildId == guildId);

        return Value switch
        {
            long number => tickets.Where(ticket => ticket.Number == number),
            TicketMessage message => tickets.Where(ticket => ticket.Publications.Any(copy =>
                copy.ChannelId == message.ChannelId && copy.MessageId == message.MessageId)),
            _ => throw new ArgumentException("A ticket number or message is required."),
        };
    }
}