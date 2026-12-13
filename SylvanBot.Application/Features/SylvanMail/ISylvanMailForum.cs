namespace SylvanBot.Application.Features.SylvanMail;

public interface ISylvanMailForum
{
    Task ValidateForumAsync(ulong guildId, ulong forumId, CancellationToken ct);

    Task<bool> EnsureStatusTagsAsync(ulong guildId, ulong forumId, CancellationToken ct);

    Task<ulong[]> ActivePostsAsync(ulong guildId, ulong forumId, CancellationToken ct);

    Task<Optional<ulong>> FindPostAsync(ulong guildId, ulong forumId, long number, CancellationToken ct);

    Task<ulong> CreatePostAsync(SylvanMailPost post, ulong roleId, string username, CancellationToken ct);

    Task<PostUpdateOutcome> SyncPostAsync(SylvanMailConversation conversation, bool close, bool refresh, CancellationToken ct);

    Task SendStatusNoticeAsync(ulong threadId, string content, CancellationToken ct);
}