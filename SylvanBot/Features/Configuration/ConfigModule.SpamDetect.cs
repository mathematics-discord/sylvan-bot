using SylvanBot.Features.Moderation;
using SylvanBot.Interactions;

namespace SylvanBot.Features.Configuration;

using DotNext;

public sealed partial class ConfigModule
{
    [Group("spam-detect", "Configure automatic bans for spam.")]
    public sealed class SpamDetectModule(SpamSettingsService settings, IHostApplicationLifetime lifetime) : SlashCommandBase
    {
        [SlashCommand("image-burst", "View or change attachment burst detection.")]
        public async Task ImageBurstAsync(
            [Summary("number-of-channels", "Distinct channels required within the burst duration.")] [MinValue(1)]
            int? numberOfChannels = null,
            [Summary("attachment-count", "Minimum attachments per qualifying message.")] [MinValue(1)]
            int? attachmentCount = null,
            [Summary("burst-duration", "Attachment burst duration in seconds.")] [MinValue(1)]
            int? burstDuration = null)
        {
            Optional<SpamDetectorOptions> result = await GetOrUpdateAsync(numberOfChannels, attachmentCount, burstDuration);

            var response = result is { HasValue: true, Value: var current }
                ? $"Image burst: {current.DistinctChannelThreshold} distinct channels, "
                + $"{current.RequiredAttachmentCount} attachments per message, within {current.Window} seconds."
                : "Spam detect is not configured for this guild.";

            await ModifyOriginalResponseAsync(message => message.Content = response);
        }

        [SlashCommand("edit-burst", "View or change rapid edit detection.")]
        public async Task EditBurstAsync(
            [Summary("edited-message-count", "Distinct messages a member must edit.")] [MinValue(1)]
            int? editedMessageCount = null,
            [Summary("edit-window-seconds", "Edit burst duration in seconds.")] [MinValue(1)]
            int? editWindowSeconds = null)
        {
            Optional<SpamDetectorOptions> result = await GetOrUpdateAsync(
                editedMessageCount: editedMessageCount,
                editWindowSeconds: editWindowSeconds);

            var response = result is { HasValue: true, Value: var current }
                ? $"Edit burst: {current.EditedMessageCount} distinct messages within {current.EditWindowSeconds} seconds."
                : "Spam detect is not configured for this guild.";

            await ModifyOriginalResponseAsync(message => message.Content = response);
        }

        private async Task<Optional<SpamDetectorOptions>> GetOrUpdateAsync(
            int? channels = null,
            int? attachments = null,
            int? burstDuration = null,
            int? editedMessageCount = null,
            int? editWindowSeconds = null)
        {
            await DeferAsync(ephemeral: true);

            var viewOnly = channels is null
                && attachments is null
                && burstDuration is null
                && editedMessageCount is null
                && editWindowSeconds is null;

            if (viewOnly)
                return await settings.GetCurrentAsync(Context.Guild.Id, lifetime.ApplicationStopping);

            SpamDetectorOptions saved = await settings.UpsertAsync(
                Context.Guild.Id,
                channels,
                attachments,
                burstDuration,
                editedMessageCount,
                editWindowSeconds,
                lifetime.ApplicationStopping);

            return new Optional<SpamDetectorOptions>(saved);
        }
    }
}