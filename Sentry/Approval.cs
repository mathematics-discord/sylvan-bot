using DotNext;

namespace Sentry;

internal sealed record Passkey(string Issuer, string Subject, string[] Methods, long AuthTime)
{
    internal bool ValidAt(DateTimeOffset started, DateTimeOffset now) =>
        Issuer == PocketId.Issuer && !string.IsNullOrWhiteSpace(Subject) && Methods.Contains("phr")
        && AuthTime > started.ToUnixTimeSeconds() && AuthTime <= now.ToUnixTimeSeconds();
}

internal sealed record Request(Identity Identity, Capability Capability, int Minutes, Member Account, string GuildName, string RoleName);
internal sealed record Review(Optional<Request> Request, DateTimeOffset Deadline);
internal enum ApprovalResult { Denied, Active, Unresolved, Identity }

internal sealed class Approval(ulong userId, string key, DateTimeOffset now)
{
    internal static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(2);

    internal ulong UserId => userId;
    internal string Key => key;
    internal Guid Link { get; } = Guid.NewGuid();
    internal Optional<Request> Request { get; set; }
    internal DateTimeOffset Deadline { get; private set; } = now.AddMinutes(5);
    internal Guid Challenge { get; private set; }
    internal bool Available => Started == default && (UserId == 0 || Request.HasValue);
    private DateTimeOffset Started { get; set; }

    internal Guid Confirm(DateTimeOffset at)
    {
        Started = at;
        Challenge = Guid.NewGuid();
        DateTimeOffset expires = at + ChallengeLifetime;
        if (expires < Deadline)
            Deadline = expires;

        return Challenge;
    }

    internal bool Consume(Passkey passkey, DateTimeOffset at)
    {
        Challenge = Guid.Empty;
        if (at >= Deadline || !passkey.ValidAt(Started, at))
            return false;

        return UserId == 0 || Request.Value.Identity.Subject == passkey.Subject;
    }
}