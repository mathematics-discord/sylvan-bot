using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNext;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;

namespace Sentry;

internal sealed class DiscordRoles(GatewayClient gateway, BotToken token, Settings settings) : IDiscordRoles
{
    private sealed record Guild(ulong Id, string Name, GuildRole[] Roles);

    private static readonly JsonSerializerOptions GuildJson = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };

    private static readonly RestRequestProperties NoRetry = new RestRequestProperties { RateLimitHandling = RestRateLimitHandling.NoRetry };
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly RestClient _rest = gateway.Rest;
    private volatile bool _verified;

    internal async Task VerifyAsync(CancellationToken cancellation)
    {
        if (_verified)
            return;

        CurrentApplication application = await _rest.GetCurrentApplicationAsync(cancellationToken: cancellation);
        if (application.Id != settings.ApplicationId || token.Id != application.Id)
            throw new InvalidOperationException("Unexpected Discord application.");

        await ReadGuildAsync(cancellation);
        _verified = true;
    }

    private async Task<Guild> ReadGuildAsync(CancellationToken cancellation)
    {
        await using Stream stream = await _rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{settings.GuildId}",
            resourceInfo: new TopLevelResourceInfo(settings.GuildId), properties: NoRetry, cancellationToken: cancellation);
        Guild? guild = await JsonSerializer.DeserializeAsync<Guild>(stream, GuildJson, cancellation);
        if (guild == null || guild.Id != settings.GuildId || !Array.Exists(guild.Roles, role => role.Id == guild.Id))
            throw new InvalidDataException("Unexpected Discord guild.");

        return guild;
    }

    public async Task<RoleCheck> InspectAsync(ulong userId, ulong roleId)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(Timeout);
        CancellationToken cancellation = timeout.Token;
        try
        {
            await VerifyAsync(cancellation);
            Guild guild = await ReadGuildAsync(cancellation);
            Dictionary<ulong, GuildRole> roles = guild.Roles
                .ToDictionary(role => role.Id);
            if (!roles.TryGetValue(roleId, out GuildRole? target))
                return await VerifyDeletionAsync(guild, roleId, cancellation);

            GuildUser bot = await _rest.GetGuildUserAsync(guild.Id, token.Id, NoRetry, cancellation);
            if (!bot.IsBot || bot.Id != token.Id || bot.GuildId != guild.Id)
                throw new InvalidDataException("Unexpected bot member.");

            int position = 0;
            ulong permissions = roles[guild.Id].Permissions;
            foreach (ulong id in bot.RoleIds)
            {
                position = Math.Max(position, roles[id].Position);
                permissions |= roles[id].Permissions;
            }

            Optional<Member> member = await ReadMemberAsync(userId, roles, cancellation);
            return new RoleCheck(guild.Id, guild.Name, member, target, position, permissions);
        }
        catch (RestRateLimitedException limit)
        {
            throw new RateLimited(TimeSpan.FromMilliseconds(limit.ResetAfter));
        }
    }

    private async Task<RoleCheck> VerifyDeletionAsync(Guild guild, ulong roleId, CancellationToken cancellation)
    {
        try
        {
            await _rest.GetGuildRoleAsync(guild.Id, roleId, NoRetry, cancellation);
            throw new InvalidDataException("Inconsistent Discord role results.");
        }
        catch (RestException error) when (error.StatusCode == HttpStatusCode.NotFound && error.Error?.Code == 10011)
        {
            return new RoleCheck(guild.Id, guild.Name, Optional<Member>.None, Optional<GuildRole>.None, 0, 0);
        }
    }

    private async Task<Optional<Member>> ReadMemberAsync(ulong userId, Dictionary<ulong, GuildRole> roles, CancellationToken cancellation)
    {
        try
        {
            GuildUser user = await _rest.GetGuildUserAsync(settings.GuildId, userId, NoRetry, cancellation);
            if (user.Id != userId || user.GuildId != settings.GuildId || user.JoinedAt == null)
                throw new InvalidDataException("Incomplete Discord member.");

            bool human = !user.IsBot && user.IsSystemUser != true && user.IsPending != true;
            ulong[] held = user.RoleIds
                .Where(roles.ContainsKey)
                .ToArray();
            return new Member(user.Id, user.Username, user.JoinedAt.Value.UtcTicks, human, held);
        }
        catch (RestException error) when (error.StatusCode == HttpStatusCode.NotFound && error.Error?.Code == 10007)
        {
            return Optional<Member>.None;
        }
    }

    private void RequireTarget(Duty duty)
    {
        if (!_verified || duty.GuildId != settings.GuildId || settings.Reserved(duty.RoleId))
            throw new InvalidOperationException("Unsafe Discord role target.");
    }

    public async Task<AddResult> AddAsync(Duty duty)
    {
        RequireTarget(duty);
        using HttpClient client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
        }) { Timeout = Timeout };
        string url = $"https://{Discord.RestHostname}/api/v10/guilds/{duty.GuildId}/members/{duty.UserId}/roles/{duty.RoleId}";
        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent([]),
        };
        request.Headers.ExpectContinue = false;
        request.Headers.Authorization = new AuthenticationHeaderValue("Bot", token.RawToken);
        request.Headers.UserAgent.ParseAdd("DiscordBot (https://github.com/mathematics-discord/sylvan-bot, 1.0)");
        using HttpResponseMessage response = await client.SendAsync(request);
        return response.StatusCode switch
        {
            HttpStatusCode.NoContent => AddResult.Granted,
            HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests => AddResult.Rejected,
            _ => AddResult.Uncertain,
        };
    }

    public async Task RemoveAsync(Duty duty)
    {
        RequireTarget(duty);
        using CancellationTokenSource timeout = new CancellationTokenSource(Timeout);
        try
        {
            await _rest.RemoveGuildUserRoleAsync(duty.GuildId, duty.UserId, duty.RoleId, NoRetry, timeout.Token);
        }
        catch (RestRateLimitedException limit)
        {
            throw new RateLimited(TimeSpan.FromMilliseconds(limit.ResetAfter));
        }
    }

    public async Task AlertAsync(Duty duty)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(Timeout);
        await VerifyAsync(timeout.Token);
        DMChannel channel = await _rest.GetDMChannelAsync(settings.OwnerId, cancellationToken: timeout.Token);
        string notice = duty.GuildId != settings.GuildId
            ? "Sentry has a duty for a different guild. Check the deployment and original guild immediately."
            : $"Sentry needs help in guild {duty.GuildId}. Check member {duty.UserId} and role {duty.RoleId}. " +
              "Remove access manually if necessary. Keep this role reserved until cleanup is resolved.";
        await _rest.SendMessageAsync(channel.Id, notice, cancellationToken: timeout.Token);
    }
}