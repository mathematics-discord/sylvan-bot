using System.Security.Cryptography;
using System.Text;

namespace Sentry;

internal sealed record Duty(
    Guid Id,
    ulong GuildId,
    ulong UserId,
    ulong RoleId,
    string Capability,
    ulong Permissions,
    long JoinedUtcTicks,
    string SubjectHash,
    DateTimeOffset Until,
    bool Confirmed = false,
    bool Ending = false)
{
    internal static string Fingerprint(string subject) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject)));
}

internal interface IDutyStore
{
    Task<List<Duty>> LoadAsync();
    Task RecordAsync(Duty duty);
    Task ConfirmAsync(Guid id);
    Task EndAsync(Guid[] ids);
    Task CompleteAsync(Guid id);
}