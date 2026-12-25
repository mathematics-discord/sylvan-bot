using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabPublication;

namespace SylvanBot.Features.Crabs;

internal sealed class CrabBoardMessage(
    string text,
    GazetteIssue? issue = null,
    string? supplement = null,
    int part = 0,
    bool controls = false,
    ulong[]? users = null)
{
    private const string Subscribe = "Subscribe to the Gazette";
    private const string Unsubscribe = "Unsubscribe";
    private readonly byte[]? _file = supplement is null ? null : Encoding.UTF8.GetBytes(supplement);

    internal GazetteIssue? Issue => issue;
    internal int Part => part;
    internal Proof? Original { get; init; }

    internal Proof Proof { get; } = new Proof(
        Hash(text),
        supplement is null ? 0 : Encoding.UTF8.GetByteCount(supplement),
        supplement is null ? null : Hash(supplement),
        controls);

    internal static bool Owned(IMessage message, ulong guild, ulong channel, ulong bot) =>
        message is IUserMessage
        && message.Source == MessageSource.Bot
        && message.Author.Id == bot
        && message.Channel is ITextChannel destination
        && destination.GuildId == guild
        && destination.Id == channel;

    internal static bool Identifies(IMessage message, Attempt attempt)
    {
        if (message.Flags?.HasFlag(MessageFlags.ComponentsV2) != true
            || message.Components.FirstOrDefault() is not TextDisplayComponent display
            || display.Id != attempt.Component)
            return false;

        string heading = display.Content.Split(separator: '\n', count: 2)[0];

        return attempt.Slot switch
        {
            Slot.Register => heading.EndsWith(CrabBoardText.UpperTitle, StringComparison.Ordinal)
                || heading.EndsWith(CrabBoardText.RegisterTitle, StringComparison.Ordinal),
            Slot.LowerRegister => heading.EndsWith(CrabBoardText.LowerTitle, StringComparison.Ordinal),
            Slot.Office => heading.EndsWith(CrabBoardText.OfficeTitle, StringComparison.Ordinal),
            Slot.Navy => heading.EndsWith(CrabBoardText.ListTitle, StringComparison.Ordinal),
            Slot.Gazette => heading.EndsWith(GazetteText.Title, StringComparison.Ordinal)
                && HasMasthead(display.Content, attempt.Issue!),
            _ => false,
        };
    }

    internal static bool SameText(IMessage message, Proof proof) =>
        message.Components.FirstOrDefault() is TextDisplayComponent display
        && string.Equals(proof.TextHash, Hash(display.Content), StringComparison.Ordinal);

    internal static bool Matches(IMessage message, Proof proof, GazetteIssue? edition)
    {
        if (!string.IsNullOrEmpty(message.Content) || message.Embeds.Count != 0 || !SameText(message, proof))
            return false;

        if (!CorrectLayout(message, proof))
            return false;

        return proof.HasFile
            ? edition is not null && HasSupplement(message, GazetteText.FileName(edition), proof.Bytes)
            : message.Attachments.Count == 0;
    }

    internal static bool ValidControls(ActionRowComponent row) => row.Components.ToArray() is
    [
        ButtonComponent { Label: Subscribe, CustomId: GazetteModule.SubscribeId, IsDisabled: false, Style: ButtonStyle.Primary },
        ButtonComponent { Label: Unsubscribe, CustomId: GazetteModule.UnsubscribeId, IsDisabled: false, Style: ButtonStyle.Secondary },
    ];

    // Components V2 can expose the file only in the component. The signed URL changes, but the attachment ID does not.
    internal static ulong? SupplementId(IMessage message)
    {
        if (message.Components.ElementAtOrDefault(1) is not FileComponent file)
            return null;

        if (!Uri.TryCreate(file.File.Url, UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            || !string.Equals(uri.Host, "cdn.discordapp.com", StringComparison.OrdinalIgnoreCase))
            return null;

        if (uri.AbsolutePath.Split('/') is not ["", "attachments", var channel, var id, var name]
            || !string.Equals(channel, message.Channel.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            || !string.Equals(name, file.Name, StringComparison.Ordinal)
            || !ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out ulong attachment)
            || attachment == 0)
            return null;

        return attachment;
    }

    internal MessageComponent Components(int component)
    {
        ComponentBuilderV2 card = new ComponentBuilderV2()
            .WithTextDisplay(text, component);

        if (_file is not null)
            card.WithFile(new FileComponentBuilder(new UnfurledMediaItemProperties($"attachment://{GazetteText.FileName(issue!)}")));

        if (controls)
        {
            ActionRowBuilder buttons = new ActionRowBuilder()
                .WithButton(Subscribe, GazetteModule.SubscribeId)
                .WithButton(Unsubscribe, GazetteModule.UnsubscribeId, ButtonStyle.Secondary);

            card.WithActionRow(buttons);
        }

        return card.Build();
    }

    internal async Task<IUserMessage> SendAsync(ITextChannel channel, MessageComponent components, RequestOptions options, ulong? notifyRole)
    {
        bool notify = notifyRole.HasValue || users is { Length: > 0 };

        AllowedMentions mentions = notify
            ? new AllowedMentions { UserIds = users is null ? [] : [.. users], RoleIds = notifyRole is { } id ? [id] : [] }
            : AllowedMentions.None;

        MessageFlags flags = notify ? MessageFlags.ComponentsV2 : MessageFlags.ComponentsV2 | MessageFlags.SuppressNotification;

        if (_file is null)
            return await channel.SendMessageAsync(
                components: components,
                flags: flags,
                allowedMentions: mentions,
                options: options);

        await using MemoryStream stream = new MemoryStream(_file, writable: false);

        return await channel.SendFileAsync(
            new FileAttachment(stream, GazetteText.FileName(issue!)),
            components: components,
            flags: flags,
            allowedMentions: mentions,
            options: options);
    }

    internal async Task EditAsync(IUserMessage message, int component, RequestOptions options)
    {
        await using MemoryStream? stream = _file is null ? null : new MemoryStream(_file, writable: false);

        await message.ModifyAsync(
            properties =>
            {
                properties.AllowedMentions = AllowedMentions.None;
                properties.Flags = MessageFlags.ComponentsV2;
                properties.Components = Components(component);

                if (stream is not null)
                    properties.Attachments = new[] { new FileAttachment(stream, GazetteText.FileName(issue!)) };
                else if (message.Attachments.Count != 0 || message.Components.Any(component => component is FileComponent))
                    properties.Attachments = Array.Empty<FileAttachment>();
            },
            options);
    }

    private static bool HasMasthead(string text, GazetteIssue edition) =>
        text.Contains("\n" + GazetteText.Masthead(edition) + "\n", StringComparison.Ordinal)
        || text.Contains("\n" + GazetteText.Masthead(edition, legacy: true) + "\n", StringComparison.Ordinal);

    private static bool CorrectLayout(IMessage message, Proof proof)
    {
        int expected = 1 + (proof.HasFile ? 1 : 0) + (proof.Controls ? 1 : 0);

        return message.Components.Count == expected
            && (!proof.Controls || (message.Components.Last() is ActionRowComponent row && ValidControls(row)));
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool HasSupplement(IMessage message, string name, int bytes)
    {
        if (message.Components.ElementAt(1) is not FileComponent file
            || file.Size != (ulong)bytes
            || !string.Equals(file.Name, name, StringComparison.Ordinal)
            || SupplementId(message) is not { } id)
            return false;

        if (message.Attachments.Count != 1)
            return message.Attachments.Count == 0;

        IAttachment attachment = message.Attachments.Single();
        return attachment.Id == id && attachment.Size == bytes && string.Equals(attachment.Filename, name, StringComparison.Ordinal);
    }
}