using System.Globalization;
using System.Text;

namespace SylvanBot.Features.Logging;

internal static class BulkDeleteTranscript
{
    public static byte[] Create(IEnumerable<(DateTimeOffset Timestamp, string Channel, string Username, string Content)> messages)
    {
        StringBuilder transcript = new StringBuilder();

        foreach ((DateTimeOffset Timestamp, string Channel, string Username, string Content) message in messages)
        {
            string timestamp = message.Timestamp.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            string channel = string.Join(" ", message.Channel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            string username = string.Join(" ", message.Username.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

            string[] lines = message.Content
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace(oldChar: '\r', newChar: '\n')
                .Replace(oldChar: '\u2028', newChar: '\n')
                .Replace(oldChar: '\u2029', newChar: '\n')
                .Split('\n');

            foreach (string line in lines)
                transcript.Append(CultureInfo.InvariantCulture, $"[{timestamp}] #{channel} {username}: {line}\n");
        }

        return Encoding.UTF8.GetBytes(transcript.ToString());
    }
}