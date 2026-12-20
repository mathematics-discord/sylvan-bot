using System.Security.Cryptography;
using System.Text;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabPublication;

namespace SylvanBot.Features.Crabs;

internal sealed class CrabBoardMessage(string text, GazetteIssue? issue = null, string? supplement = null)
{
    private readonly byte[]? _file = supplement is null ? null : Encoding.UTF8.GetBytes(supplement);

    internal GazetteIssue? Issue => issue;
    internal Proof Proof => new Proof(Hash(text), _file?.Length ?? 0, _file is null ? null : Convert.ToHexString(SHA256.HashData(_file)));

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

        var heading = display.Content.Split(separator: '\n', count: 2)[0];

        return attempt.Slot switch
        {
            Slot.Register => heading.EndsWith(CrabBoardText.RegisterTitle, StringComparison.Ordinal),
            Slot.Office => heading.EndsWith(CrabBoardText.OfficeTitle, StringComparison.Ordinal),
            Slot.Navy => heading.EndsWith(CrabBoardText.ListTitle, StringComparison.Ordinal),
            Slot.Gazette => heading.EndsWith(GazetteText.Title, StringComparison.Ordinal)
                && display.Content.Contains("\n" + GazetteText.Masthead(attempt.Issue!) + "\n", StringComparison.Ordinal),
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

        return proof.HasFile
            ? edition is not null && HasSupplement(message, GazetteText.FileName(edition), proof.Bytes)
            : message.Components.Count == 1 && message.Attachments.Count == 0;
    }

    internal MessageComponent Components(int component)
    {
        ComponentBuilderV2 card = new ComponentBuilderV2()
            .WithTextDisplay(text, component);

        if (_file is not null)
            card.WithFile(new FileComponentBuilder(new UnfurledMediaItemProperties($"attachment://{GazetteText.FileName(issue!)}")));

        return card.Build();
    }

    internal async Task<IUserMessage> SendAsync(ITextChannel channel, MessageComponent components, RequestOptions options)
    {
        if (_file is null)
            return await channel.SendMessageAsync(
                components: components,
                flags: MessageFlags.ComponentsV2,
                allowedMentions: AllowedMentions.None,
                options: options);

        await using MemoryStream stream = new MemoryStream(_file, writable: false);

        return await channel.SendFileAsync(
            new FileAttachment(stream, GazetteText.FileName(issue!)),
            components: components,
            flags: MessageFlags.ComponentsV2,
            allowedMentions: AllowedMentions.None,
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
                else if (message.Attachments.Count != 0)
                    properties.Attachments = Array.Empty<FileAttachment>();
            },
            options);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool HasSupplement(IMessage message, string name, int bytes)
    {
        if (message.Attachments.Count != 1 || message.Components.Count != 2 || message.Components.Last() is not FileComponent file)
            return false;

        IAttachment attachment = message.Attachments.Single();

        return attachment.Id != 0
            && attachment.Size == bytes
            && string.Equals(attachment.Filename, name, StringComparison.Ordinal)
            && string.Equals(file.Name, name, StringComparison.Ordinal)
            && file.Size == (ulong)bytes;
    }
}