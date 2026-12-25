using System.Net;
using Discord.Net;
using Discord.Rest;
using SylvanBot.Application.Features.SylvanMail;

namespace SylvanBot.Features.SylvanMail;

internal static class SylvanMailRequests
{
    public static RequestOptions Options(CancellationToken ct) => new RequestOptions { CancelToken = ct, RetryMode = RetryMode.AlwaysFail };

    public static async Task<T> AcceptedAsync<T>(Func<Task<T>> send)
    {
        try
        {
            return await send();
        }
        catch (RateLimitedException exception)
        {
            throw new BotCommandException("Discord rate-limited the request. No automatic retry.", exception);
        }
        catch (HttpException exception) when ((int)exception.HttpCode is >= 400 and < 500 && exception.HttpCode != HttpStatusCode.RequestTimeout)
        {
            throw new BotCommandException("Discord refused the request. No automatic retry.", exception);
        }
        catch (Exception exception)
        {
            throw new SylvanMailUnconfirmedException(exception);
        }
    }

    public static async Task<IMessageChannel> MessageChannelAsync(
        DiscordSocketClient client,
        ulong channelId,
        CancellationToken ct,
        RetryMode retryMode = RetryMode.AlwaysFail)
    {
        RequestOptions options = Options(ct);
        options.RetryMode = retryMode;
        RestChannel channel = await client.Rest.GetChannelAsync(channelId, options);

        return channel as IMessageChannel ?? throw new BotCommandException("The delivery channel is inaccessible.");
    }

    public static DotNext.Optional<string> FormatResponse(int? httpCode, int? discordCode, string? reason)
    {
        List<string> codes = [];

        if (httpCode > 0)
            codes.Add($"HTTP {httpCode}");

        if (discordCode.HasValue)
            codes.Add($"Discord {discordCode}");

        string label = string.Join(", ", codes);

        if (string.IsNullOrWhiteSpace(reason))
            return label.Length == 0 ? default(DotNext.Optional<string>) : label;

        return label.Length == 0 ? reason : $"{label}: {reason}";
    }

    public static void LogFailure(ILogger logger, string stage, ulong sourceId, Exception exception) =>
        logger.Warning(
            "ModMail {Stage} failed for source {SourceId}: {ExceptionType}",
            stage,
            sourceId,
            exception.GetType().Name);
}