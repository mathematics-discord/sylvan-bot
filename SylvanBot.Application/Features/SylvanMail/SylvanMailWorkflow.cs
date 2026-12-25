using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailWorkflow(
    IDbContextFactory<BotDbContext> contexts,
    ISylvanMailDiscord discord,
    ISylvanMailForum forum,
    SylvanMailConfiguration configuration,
    SylvanMailConversations conversations,
    ILogger<SylvanMailWorkflow> logger)
{
    public const string Unavailable = "ModMail is temporarily unavailable. Your message was not relayed.";

    public async Task RelayAsync(SylvanMailMessage message, CancellationToken ct, CancellationToken stoppingToken)
    {
        if (configuration.Current is not { } settings)
        {
            await NotifyAsync(message, Unavailable, stoppingToken);
            return;
        }

        string prefix;
        byte[][] files;
        (ulong ThreadId, bool NewPost, bool Ping) post;

        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

            SylvanMailSilence? silence = await db.SylvanMailSilences
                .AsNoTracking()
                .FirstOrDefaultAsync(SylvanMailSilence.Covering(settings.GuildId, message.AuthorId, message.Timestamp), ct);

            if (silence is not null)
            {
                await NotifyAsync(message, silence.Refusal(), stoppingToken);
                return;
            }

            await forum.ValidateForumAsync(settings.GuildId, settings.ForumId, ct);

            try
            {
                files = await PrepareAsync(message, ct);
            }
            catch (BotCommandException rejection)
            {
                await NotifyAsync(message, rejection.Message, stoppingToken);
                return;
            }

            prefix = await discord.InboundPrefixAsync(settings.GuildId, message, ct);
            post = await conversations.ReceiveAsync(db, settings, message, ct);
        }
        catch (Exception error)
        {
            LogFailure(message, error);
            await NotifyAsync(message, Unavailable, stoppingToken);
            return;
        }

        Task ping = post.Ping ? forum.PingAsync(settings, post.ThreadId, ct) : Task.CompletedTask;
        SylvanMailDestination destination = new SylvanMailDestination(SylvanMailDestinationKind.StaffThread, post.ThreadId);
        SylvanMailDeliveryOutcome outcome = await PublishAsync(message, destination, prefix, files, ct);

        if (outcome.State != SylvanMailDeliveryState.Delivered)
        {
            await Task.WhenAll(
                ping,
                NotifyAsync(message, outcome.MemberDetail, stoppingToken),
                ReportStaffAsync(post.ThreadId, message.SourceMessageId, outcome.StaffDetail, reply: false, stoppingToken));

            return;
        }

        try
        {
            await Task.WhenAll(
                ping,
                NotifyAsync(message, "Delivered to the Moderation Team", stoppingToken),
                post.NewPost ? discord.SendTicketListAsync(settings.GuildId, post.ThreadId, message.AuthorId, ct) : Task.CompletedTask);
        }
        catch (Exception error)
        {
            LogFailure(message, error);
        }
    }

    public async Task NotifyAsync(SylvanMailMessage message, string text, CancellationToken ct)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            SylvanMailDestination dm = new SylvanMailDestination(SylvanMailDestinationKind.MemberDm, message.SourceChannelId);
            await discord.SendTextAsync(dm, text, timeout.Token);
        }
        catch (Exception error)
        {
            LogFailure(message, error);
        }
    }

    public async Task<ulong> RecipientAsync(ulong guildId, ulong forumId, ulong threadId, CancellationToken ct)
    {
        await using BotDbContext db = await contexts.CreateDbContextAsync(ct);

        return await SylvanMailConversations.CurrentPosts(db)
                .Where(item => item.GuildId == guildId && item.ForumId == forumId && item.ThreadId == threadId)
                .Select(item => (ulong?)item.UserId)
                .SingleOrDefaultAsync(ct)
            ?? throw new BotCommandException("The conversation is no longer mapped to this post.");
    }

    public async Task<SylvanMailDeliveryOutcome> SendReplyAsync(
        SylvanMailMessage message,
        ulong userId,
        DateTimeOffset expiry,
        CancellationToken ct)
    {
        byte[][] files = await PrepareAsync(message, ct);

        ulong channelId = await discord.OpenDmAsync(userId, ct);
        SylvanMailDestination destination = new SylvanMailDestination(SylvanMailDestinationKind.MemberDm, channelId, expiry);
        return await PublishAsync(message, destination, message.OutboundPrefix, files, ct);
    }

    public SylvanMailDeliveryOutcome Unsent(string detail, Exception error) =>
        new SylvanMailDeliveryOutcome(SylvanMailDeliveryState.Unpublished, detail, discord.ResponseDetails(error));

    public async Task ReportStaffAsync(
        ulong threadId,
        ulong sourceId,
        string detail,
        bool reply = true,
        CancellationToken ct = default)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            await discord.ReportAsync(threadId, sourceId, detail, reply, timeout.Token);
        }
        catch (Exception error)
        {
            logger.LogWarning("ModMail notice failed for {SourceId}: {Error}", sourceId, error.GetType().Name);
        }
    }

    private async Task<byte[][]> PrepareAsync(SylvanMailMessage message, CancellationToken ct)
    {
        if (SylvanMailContent.ValidationError(message).TryGet(out string? error))
            throw new BotCommandException(error);

        byte[][] files = new byte[message.Attachments.Length][];

        for (int index = 0; index < files.Length; index++)
            files[index] = await discord.DownloadAsync(message.Attachments[index], ct);

        return files;
    }

    private async Task<SylvanMailDeliveryOutcome> PublishAsync(
        SylvanMailMessage message,
        SylvanMailDestination destination,
        string prefix,
        byte[][] files,
        CancellationToken ct)
    {
        int confirmed = 0;

        try
        {
            foreach (string chunk in SylvanMailContent.SplitContent(message.Content, 2000 - prefix.Length))
            {
                await discord.SendTextAsync(destination, prefix + chunk, ct);
                confirmed++;

                if (confirmed == 1)
                    destination = destination with { ExpiresAt = null };
            }

            for (int index = 0; index < files.Length; index++)
            {
                await discord.SendAttachmentAsync(destination, message.Attachments[index], files[index], prefix, ct);
                confirmed++;

                if (confirmed == 1)
                    destination = destination with { ExpiresAt = null };
            }

            return SylvanMailDeliveryOutcome.Complete;
        }
        catch (Exception error)
        {
            LogFailure(message, error);
            return SylvanMailDeliveryOutcome.FromFailure(confirmed, error, discord.ResponseDetails(error));
        }
    }

    private void LogFailure(SylvanMailMessage message, Exception error) =>
        logger.LogWarning(
            "ModMail failed for {SourceId}: {Error}",
            message.SourceMessageId,
            error.GetBaseException().GetType().Name);
}