using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailConversations(ISylvanMailForum forum, SylvanMailLifecycle lifecycle)
{
    public async Task<SylvanMailConversation> GetOrCreateAsync(
        BotDbContext db,
        SylvanMailSettings settings,
        SylvanMailMessage message,
        SylvanMailOperation operation,
        SylvanMailConversation? conversation,
        CancellationToken ct)
    {
        if (conversation?.ThreadId is not null)
        {
            if (await lifecycle.SyncAsync(db, conversation, ct) is not PostUpdateOutcome.Missing)
                return conversation;

            conversation.Retired = true;
            await db.SaveChangesAsync(ct);
            conversation = null;
        }

        if (conversation is null)
        {
            conversation = new SylvanMailConversation { GuildId = settings.GuildId, ForumId = settings.ForumId, UserId = message.AuthorId };

            conversation.ReceiveMail();
            db.SylvanMailConversations.Add(conversation);
        }

        operation.ConversationId = conversation.Id;
        await db.SaveChangesAsync(ct);

        await CreateOrRecoverPostAsync(db: db, conversation: conversation, roleId: settings.RoleId, username: message.Username, ct: ct);

        return conversation;
    }

    internal static IQueryable<SylvanMailConversation> CurrentPosts(BotDbContext db) =>
        db.SylvanMailConversations
            .Where(item => item.ThreadId != null && !item.Retired)
            .Where(item => db.SylvanMailSettings.Any(settings => settings.GuildId == item.GuildId && settings.ForumId == item.ForumId));

    private async Task CreateOrRecoverPostAsync(
        BotDbContext db,
        SylvanMailConversation conversation,
        ulong roleId,
        string username,
        CancellationToken ct)
    {
        if (conversation.CreationStarted)
        {
            Optional<ulong> found = await forum.FindPostAsync(
                guildId: conversation.GuildId,
                forumId: conversation.ForumId,
                number: conversation.Number,
                ct: ct);

            if (found is not { HasValue: true, Value: var recoveredThread })

                throw new BotCommandException(
                    "An earlier post creation has an uncertain outcome. No replacement was created; staff must reconcile the saved attempt.");

            conversation.ThreadId = recoveredThread;
        }
        else
        {
            conversation.CreationStarted = true;
            await db.SaveChangesAsync(ct);

            try
            {
                conversation.ThreadId = await forum.CreatePostAsync(
                    new SylvanMailPost
                    {
                        GuildId = conversation.GuildId, ForumId = conversation.ForumId, Number = conversation.Number, UserId = conversation.UserId,
                    },
                    roleId: roleId,
                    username: username,
                    ct: ct);
            }
            catch (BotCommandException)
            {
                // A definite refusal made no post. Only ambiguous requests require marker reconciliation.
                conversation.CreationStarted = false;
                await db.SaveChangesAsync(CancellationToken.None);

                throw;
            }
        }

        await db.SaveChangesAsync(ct);

        if (await lifecycle.SyncAsync(db, conversation, ct) is PostUpdateOutcome.Missing)
            throw new BotCommandException("The post disappeared before relay. This message was not sent.");
    }
}