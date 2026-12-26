using System.Net;
using Discord.Net;

namespace SylvanBot.Features.SylvanMail;

internal static class SylvanMailRequests
{
    public static RequestOptions Options(CancellationToken ct) =>
        new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit };

    public static bool Refused(Exception error) =>
        error is RateLimitedException
        || (error is HttpException http && http.HttpCode != HttpStatusCode.RequestTimeout && (int)http.HttpCode is >= 400 and < 500);

    public static RequestOptions ReactionOptions(CancellationToken ct) =>
        new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit, UseSystemClock = false };

    public static DotNext.Optional<string> ResponseDetails(Exception error)
    {
        while (error is not HttpException && error.InnerException is { } cause)
            error = cause;

        if (error is not HttpException http)
            return default;

        List<string> codes = [];

        if ((int)http.HttpCode > 0)
            codes.Add($"HTTP {(int)http.HttpCode}");

        if (http.DiscordCode is { } code)
            codes.Add($"Discord {(int)code}");

        string label = string.Join(", ", codes);

        if (!string.IsNullOrWhiteSpace(http.Reason))
            return label.Length == 0 ? http.Reason : $"{label}: {http.Reason}";

        return label.Length == 0 ? default(DotNext.Optional<string>) : label;
    }

    public static async Task<bool> AttemptAsync(
        ILogger logger,
        IHostApplicationLifetime lifetime,
        string stage,
        ulong id,
        Func<CancellationToken, Task> action,
        CancellationToken ct = default,
        int seconds = 10)
    {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping, ct);
        budget.CancelAfter(TimeSpan.FromSeconds(seconds));

        try
        {
            budget.Token.ThrowIfCancellationRequested();
            await action(budget.Token);
            return true;
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested || ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error)
        {
            LogFailure(logger, stage, id, error);
            return false;
        }
    }

    public static void LogFailure(ILogger logger, string stage, ulong sourceId, Exception exception) =>
        logger.Warning(
            "ModMail {Stage} failed for source {SourceId}: {ExceptionType}",
            stage,
            sourceId,
            exception.GetType().Name);
}