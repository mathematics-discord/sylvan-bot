using Discord.Net;
using SylvanBot.Application.Features.Crabs;
using static SylvanBot.Application.Features.Crabs.CrabPublication;

namespace SylvanBot.Features.Crabs;

internal sealed partial class CrabPublicationRun
{
    // Only failed deletions wait for the next sweep. New posts and redactions remain eligible immediately.
    private async Task CleanAsync(HashSet<ulong> deferred)
    {
        if (!_state.BoardsInOrder(_destination))
            return;

        foreach (Post post in _state.Retiring)
        {
            if (!await RemoveAsync(post.Identity.Channel, post.Id, post.Identity, deferred))
                continue;

            await SaveAsync(_state.Cleaned(post.Id));
        }

        if (settings.MessageId != 0 && settings.ChannelId != 0 && await RemoveAsync(settings.ChannelId, settings.MessageId, identity: null, deferred))
            await SaveAsync(_state, legacyRemoved: true);
    }

    private async Task<bool> RemoveAsync(ulong channelId, ulong id, Attempt? identity, HashSet<ulong> deferred)
    {
        if (deferred.Contains(id) || Array.Exists(_state.Active, post => post.Id == id) || Array.Exists(_state.InPrint, post => post.Id == id))
            return false;

        using ActivityLog log = BeginLog("cleanup", identity);

        try
        {
            ITextChannel channel = await ChannelAsync(channelId);
            IUserMessage? message = await ReadAsync(channel, id, identity);

            if (message is not null)
                await message.DeleteAsync(_request);

            log.Outcome = message is null ? "absent" : "removed";
            return true;
        }
        catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.UnknownMessage)
        {
            log.Outcome = "absent";
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            deferred.Add(id);
            Diagnostics.Warning("Crab cleanup pending for channel {ChannelId} post {MessageId} ({FailureType})", channelId, id, ex.GetType().Name);
            return false;
        }
    }
}
