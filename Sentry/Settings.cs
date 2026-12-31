using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DotNext;
using Npgsql;

namespace Sentry;

internal sealed record Identity(ulong DiscordId, string Issuer, string Subject);

internal sealed record Capability(string Key, ulong RoleId, ulong Permissions, ulong[] StandingRoles, int MaximumMinutes)
{
    internal bool Eligible(IReadOnlyCollection<ulong> roles) => StandingRoles
        .Any(roles.Contains);

    internal int Duration(Optional<int> minutes)
    {
        int duration = minutes.HasValue ? minutes.Value : Math.Min(60, MaximumMinutes);
        return duration >= 1 && duration <= MaximumMinutes ? duration : 0;
    }
}

internal sealed record Settings(
    ulong ApplicationId,
    ulong GuildId,
    ulong OwnerId,
    ulong[] ProtectedRoles,
    string Origin,
    string ApacheProxy,
    string ClientId,
    Capability[] Capabilities)
{
    internal const ulong Administrator = 1UL << 3;
    internal const ulong ManageRoles = 1UL << 28;
    internal const string StagingOrigin = "https://sudo-staging.ratgirl.dev";
    internal const string ProductionOrigin = "https://sudo.ratgirl.dev";

    [JsonIgnore]
    internal Identity[] Identities { get; init; } = [];

    internal bool Reserved(ulong roleId) =>
        roleId == GuildId || ProtectedRoles.Contains(roleId) || Array.Exists(Capabilities, capability => capability.StandingRoles.Contains(roleId));

    internal Optional<Capability> Find(string key) =>
        Array.Find(Capabilities, capability => capability.Key == key) is { } found ? found : Optional<Capability>.None;

    internal Optional<Identity> Mapping(ulong userId) =>
        Array.Find(Identities, identity => identity.DiscordId == userId) is { } found ? found : Optional<Identity>.None;

    internal void Validate(bool staging)
    {
        string expectedOrigin = staging ? StagingOrigin : ProductionOrigin;
        if (Origin != expectedOrigin || !IPAddress.TryParse(ApacheProxy, out _) || string.IsNullOrWhiteSpace(ClientId))
            throw new InvalidDataException("Invalid HTTPS origin, Apache proxy address, or OIDC client ID.");

        if (GuildId == 0 || ApplicationId == 0 || OwnerId == 0 || OwnerId == ApplicationId || ProtectedRoles.Contains(0UL))
            throw new InvalidDataException("Invalid Sentry Discord IDs.");

        ValidateCapabilities();
        ValidateIdentities();
    }

    private bool SafeRoles(Capability capability) =>
        capability.RoleId != 0 && !Reserved(capability.RoleId) && (capability.Permissions & Administrator) == 0
        && capability.StandingRoles.Length > 0 && !capability.StandingRoles.Contains(0UL) && !capability.StandingRoles.Contains(GuildId);

    private void ValidateCapabilities()
    {
        HashSet<string> keys = [];
        HashSet<ulong> targets = [];
        foreach (Capability capability in Capabilities)
        {
            bool validKey = Regex.IsMatch(capability.Key, @"\A[a-z0-9][a-z0-9_-]{0,31}\z") && keys.Add(capability.Key);
            if (!validKey || !targets.Add(capability.RoleId) || !SafeRoles(capability) || capability.MaximumMinutes < 1)
                throw new InvalidDataException("Unsafe or duplicate capability configuration.");
        }
    }

    private void ValidateIdentities()
    {
        HashSet<ulong> users = [];
        HashSet<string> subjects = [];
        foreach (Identity identity in Identities)
        {
            if (identity.DiscordId == 0 || identity.DiscordId == ApplicationId || !users.Add(identity.DiscordId)
                || identity.Issuer != PocketId.Issuer || string.IsNullOrWhiteSpace(identity.Subject) || !subjects.Add(identity.Subject))
                throw new InvalidDataException("Invalid or duplicate identity binding.");
        }
    }
}

internal static class Inputs
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    internal static Settings Load(bool staging)
    {
        Settings settings = Read<Settings>("settings.json") with { Identities = Read<Identity[]>("mappings.json") };
        settings.Validate(staging);
        return settings;
    }

    private static T Read<T>(string name) => JsonSerializer.Deserialize<T>(Secret(name), Json) ?? throw new InvalidDataException();

    internal static string Secret(string name)
    {
        string directory = Environment.GetEnvironmentVariable("SENTRY_SECRETS") ?? "/run/secrets";
        string value = File.ReadAllText(Path.Combine(directory, name)).TrimEnd('\r', '\n');
        return !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidDataException("Empty Sentry input.");
    }

    internal static string ConnectionString() => new NpgsqlConnectionStringBuilder
    {
        Host = Environment.GetEnvironmentVariable("SENTRY_DB_HOST") ?? "db",
        Port = int.Parse(Environment.GetEnvironmentVariable("SENTRY_DB_PORT") ?? "5432"),
        Database = "sentry",
        Username = "sentry",
        Password = Secret("postgres_password"),
        Timeout = 5,
        CommandTimeout = 5,
    }.ConnectionString;
}
