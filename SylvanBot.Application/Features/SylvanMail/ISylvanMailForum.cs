namespace SylvanBot.Application.Features.SylvanMail;

public interface ISylvanMailForum
{
    Task ValidateForumAsync(ulong guildId, ulong forumId, CancellationToken ct);

    Task<bool> EnsureStatusTagsAsync(ulong guildId, ulong forumId, CancellationToken ct);

    Task<ulong> RecoverPostAsync(SylvanMailConversation post, CancellationToken ct);

    Task<(ulong ThreadId, bool StatusPending)> CreatePostAsync(SylvanMailConversation post, ulong roleId, string username, CancellationToken ct);

    Task PingAsync(SylvanMailSettings settings, ulong threadId, CancellationToken ct);

    Task<PostUpdateOutcome> SyncPostAsync(SylvanMailConversation conversation, bool close, bool refresh, CancellationToken ct);
}