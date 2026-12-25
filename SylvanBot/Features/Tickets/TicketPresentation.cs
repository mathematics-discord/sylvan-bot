using System.Globalization;
using System.Text;
using SylvanBot.Application.Features.Tickets;
using static System.StringComparison;

namespace SylvanBot.Features.Tickets;

internal static class TicketPresentation
{
    internal const int InlineCommentLimit = 3500;

    internal static string Link(ulong guildId, ulong channelId, ulong messageId) => $"https://discord.com/channels/{guildId}/{channelId}/{messageId}";

    internal static string ActionName(TicketAction action) => action switch
    {
        TicketAction.VoiceMute => "Voice mute",
        TicketAction.VoiceDeafen => "Voice deafen",
        _ => action.ToString(),
    };

    internal static MessageComponent Buttons(Ticket ticket, TicketActor actor)
    {
        ComponentBuilder builder = new ComponentBuilder();
        bool isNote = ticket.Action == TicketAction.Note;
        bool senior = actor.IsAdministrator || actor.CanViewAuditLog;

        if (ticket.CanCorrect(actor))
            builder.WithButton("Edit", $"ticket:edit:{ticket.Number}");

        if (!ticket.Hidden && (isNote || senior))
            builder.WithButton(
                "Hide",
                isNote ? $"ticket:hide:{ticket.Number}" : $"ticket:moderation-hide:{ticket.Number}:{ticket.Version}",
                ButtonStyle.Danger);

        if (isNote || !senior)
            return builder.Build();

        string label = ticket.IsApproved ? "Approved" : "Approve";

        builder.WithButton(
            label,
            $"ticket:approve:{ticket.Number}:{ticket.Version}",
            ButtonStyle.Success,
            disabled: ticket.IsApproved);

        return builder.Build();
    }

    internal static string ActionDescription(Ticket ticket)
    {
        string subject = $"<@{ticket.SubjectUserId}>";
        string moderator = $"<@{ticket.ModeratorUserId}>";

        return ticket.Action switch
        {
            TicketAction.Note => $"**Note** for {subject} by {moderator}",
            TicketAction.Ban => $"{subject} banned by {moderator}",
            TicketAction.Timeout => $"{subject} timed out by {moderator}",
            TicketAction.VoiceMute => $"{subject} muted by {moderator}",
            TicketAction.VoiceDeafen => $"{subject} deafened by {moderator}",
            TicketAction.Kick => $"{subject} kicked by {moderator}",
            _ => $"{subject} given <@&{ticket.RoleId}> by {moderator}",
        };
    }

    internal static string PromptText(Ticket ticket)
    {
        if (ticket.Complete)
            return "Use **Edit** to review or adjust this ticket.";

        return ticket.Action == TicketAction.Kick
            ? "Send a comment here or use **Edit**."
            : "Send a comment here, optionally starting with a duration (e.g. `3 days, repeated spam`), or use **Edit**.";
    }

    internal static string RelatedTicket(
        ulong guildId,
        long number,
        TicketMessage? post,
        TicketAction action,
        string role,
        string status,
        bool uncommented)
    {
        string label = post is null ? $"#{number}" : $"[#{number}]({Link(guildId, post.ChannelId, post.MessageId)})";

        string description = action switch
        {
            TicketAction.Note => "Note",
            TicketAction.Kick => "Kicked",
            TicketAction.Ban => "Banned",
            TicketAction.VoiceMute => "VC Muted",
            TicketAction.VoiceDeafen => "VC Deafened",
            TicketAction.Role => $"Role {Format.Sanitize(role)}",
            TicketAction.Timeout => "Timed out",
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };

        string state = status switch
        {
            TicketStatus.Active or TicketStatus.Applied or TicketStatus.NotApplicable => "In Effect",
            TicketStatus.Reverted => "Manually reverted",
            _ => status,
        };

        if (uncommented)
            state += ", Uncommented";

        return $"{label}: **{description}** ({state})";
    }

    internal static IEnumerable<Embed> RelatedTickets(IEnumerable<string> entries)
    {
        string text = string.Empty;
        string separator = "User has outstanding tickets: ";

        foreach (string entry in entries)
        {
            if (text.Length + separator.Length + entry.Length > 2000)
            {
                yield return History(text);

                text = string.Empty;
                separator = string.Empty;
            }

            text += separator + entry;
            separator = ", ";
        }

        if (text.Length > 0)
            yield return History(text);
    }

    internal static async Task ShowAsync(Ticket ticket, Func<Action<MessageProperties>, Task> update)
    {
        await using MemoryStream? stream = ticket.Comment.Length > InlineCommentLimit
            ? new MemoryStream(Encoding.UTF8.GetBytes(ticket.Comment))
            : null;

        await update(properties =>
        {
            properties.Content = string.Empty;
            properties.Embeds = new[] { Describe(ticket) };
            properties.Components = new ComponentBuilder().Build();

            properties.Attachments = stream is null
                ? Array.Empty<FileAttachment>()
                : new[] { new FileAttachment(stream, $"{ticket.Number}-comment.txt") };

            properties.AllowedMentions = AllowedMentions.None;
        });
    }

    internal static Embed Describe(Ticket ticket)
    {
        bool isNote = ticket.Action == TicketAction.Note;
        string description = ActionDescription(ticket);
        string status = string.Empty;

        if (string.Equals(ticket.Status, TicketStatus.Reverted, Ordinal))
            status = " (REVERTED)";
        else if (!isNote && !ticket.IsApproved)
            status = " (UNAPPROVED)";

        EmbedBuilder embed = new EmbedBuilder()
            .WithAuthor($"Ticket #{ticket.Number}")
            .WithTitle(ActionName(ticket.Action) + status + (isNote && ticket.Hidden ? " · Hidden" : string.Empty))
            .WithColor(ModerationColour(ticket))
            .WithTimestamp(ticket.CreatedAtUtc);

        if (ticket.Action == TicketAction.Ban)
            embed.WithThumbnailUrl("https://media.tenor.com/PHREyAefRckAAAAM/packwatch.gif");

        switch (ticket.Comment.Length)
        {
            case > InlineCommentLimit:
                description += "\n\nThe full comment is attached.";
                break;
            case > 0:
                description += $"\n\n{ticket.Comment}";
                break;
        }

        embed.WithDescription(description);
        embed.AddField("User ID", FormatId(ticket.SubjectUserId), inline: true);
        embed.AddField("Moderator ID", FormatId(ticket.ModeratorUserId), inline: true);

        if (ticket.Action != TicketAction.Kick)
            embed.AddField(
                "Duration",
                ticket.DurationSeconds is { } seconds
                    ? TimeSpan.FromSeconds(seconds).ToString()
                    : "**Permanent**",
                inline: true);

        if (ticket.ExpiresAtUtc is { } expiry)
            embed.AddField(
                ticket.Action is TicketAction.VoiceMute or TicketAction.VoiceDeafen ? "Descriptive end" : "Expires",
                FormatExpiry(expiry),
                inline: true);

        switch (ticket.Action)
        {
            case TicketAction.VoiceMute or TicketAction.VoiceDeafen:
                embed.AddField("Voice restriction", "Use Revert Ticket to lift this restriction. Its duration is descriptive.");
                break;
            case TicketAction.Role:
                embed.AddField("Role", $"<@&{ticket.RoleId}> (`{ticket.RoleId}`)", inline: true);
                break;
        }

        if (ticket.Pending is not null)
            embed.AddField("Pending", "Expiry or a Discord change is awaiting confirmation.");

        if (ticket is { ExpirySuspended: true, Status: TicketStatus.Active, Action: not (TicketAction.VoiceMute or TicketAction.VoiceDeafen) })
            embed.AddField(
                ticket.Action == TicketAction.Timeout ? "Enforcement paused" : "Expiry paused",
                "Automatic changes are paused because the saved restriction could not be verified. Use Edit to set a new duration.");

        AddHistory(embed, ticket);

        return embed.Build();

        string FormatId(ulong id)
        {
            return id.ToString(CultureInfo.InvariantCulture);
        }
    }

    internal static string OperationalDetails(Ticket ticket)
    {
        string text = ticket.Complete ? "Details complete." : "A nonblank comment is required.";

        if (ticket.SendUncertain)
            text += " Channel publication is unconfirmed. Check the tickets channel.";

        if (ticket.ReminderExempt)
            text += " Automated action; no moderator reminder required.";

        if (ticket.Pending is not null)
            text += " A Discord change is awaiting reconciliation.";

        if (ticket is { ExpirySuspended: true, Action: not (TicketAction.VoiceMute or TicketAction.VoiceDeafen) })
            text += ticket.Action == TicketAction.Timeout
                ? " Automatic timeout changes are paused. Use Edit to set a new duration."
                : " Automatic expiry is paused. Use Edit to set a new duration.";

        return text;
    }

    internal static string? FormatHistory(TicketHistoryEntry entry)
    {
        if (string.Equals(entry.Action, TicketHistoryAction.Historical, Ordinal))
            return entry.Description ?? entry.HistoricalText;

        if (entry.ModeratorId is null or 0)
            return null;

        string? action = entry.Action switch
        {
            TicketHistoryAction.Approved => "approved",
            TicketHistoryAction.SetComment => "set comment",
            TicketHistoryAction.AppendedComment => "appended comment",
            TicketHistoryAction.SetDuration => entry.DurationSeconds switch
            {
                long.MaxValue => "set duration to Permanent",
                long seconds => "set duration to " + TimeSpan.FromSeconds(seconds).ToString(@"d\.hh\:mm\:ss", CultureInfo.InvariantCulture),
                null => throw new InvalidOperationException("Duration history has no duration."),
            },
            "HideRequested" => "requested hide",
            TicketHistoryAction.Hidden => "hid",
            TicketHistoryAction.Unhidden => "unhid",
            TicketHistoryAction.StaffReverted => "reverted the action",
            _ => null,
        };

        if (action is null)
            return null;

        DateTimeOffset timestamp = entry.Timestamp ?? throw new InvalidOperationException("Moderator history has no timestamp.");
        return $"- <@{entry.ModeratorId}> {action} at <t:{timestamp.ToUnixTimeSeconds()}:f>";
    }

    private static Embed History(string description) =>
        new EmbedBuilder()
            .WithColor(0xFF9900)
            .WithDescription(description)
            .Build();

    private static string FormatExpiry(DateTimeOffset expiry)
    {
        long timestamp = expiry.ToUnixTimeSeconds();
        return $"<t:{timestamp}:F>, <t:{timestamp}:R>";
    }

    private static void AddHistory(EmbedBuilder embed, Ticket ticket)
    {
        Stack<string> lines = new Stack<string>();
        int length = 0;

        foreach (TicketHistoryEntry entry in ticket.ModificationHistory.OrderByDescending(entry => entry.Sequence))
        {
            string? line = FormatHistory(entry);

            if (line is null)
                continue;

            if (length + line.Length + 1 > 950)
            {
                lines.Push("Earlier changes omitted from this view.");
                break;
            }

            lines.Push(line);
            length += line.Length + 1;
        }

        if (lines.Count > 0)
            embed.AddField("Modification history", string.Join(separator: '\n', lines), inline: false);
    }

    private static Color ModerationColour(Ticket ticket)
    {
        (int Pending, int Complete, int Ended) palette = ticket.Action switch
        {
            TicketAction.Note => (Pending: 0xFFFFFF, Complete: 0xFFFFFF, Ended: 0x666666),
            TicketAction.Ban => (Pending: 0xFF6666, Complete: 0xFF0000, Ended: 0x990000),
            TicketAction.Timeout => (Pending: 0xBBFF55, Complete: 0x99FF00, Ended: 0x559900),
            TicketAction.Kick => (Pending: 0xFFBB55, Complete: 0xFF9900, Ended: 0x995500),
            TicketAction.VoiceDeafen => (Pending: 0xCC66FF, Complete: 0x9900FF, Ended: 0x550099),
            TicketAction.Role => (Pending: 0xFFFF99, Complete: 0xFFFF00, Ended: 0x999900),
            _ => (Pending: 0xFF55BB, Complete: 0xFF0099, Ended: 0x990055),
        };

        int colour = ticket.Complete ? palette.Complete : palette.Pending;

        if (ticket.Status is TicketStatus.Expired or TicketStatus.Reverted)
            colour = palette.Ended;

        if (ticket.Hidden)
            colour = 0x000000;

        return new Color((uint)colour);
    }
}