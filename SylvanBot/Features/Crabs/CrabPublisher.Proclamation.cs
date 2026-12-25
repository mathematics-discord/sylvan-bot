using System.Globalization;
using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

public sealed partial class CrabPublisher
{
    private volatile bool _orderReady;

    private static async Task<ulong> FindOrderAsync(ITextChannel channel, Proclamation order, RequestOptions request)
    {
        ulong before = 0;
        ulong found = 0;

        do
        {
            IAsyncEnumerable<IReadOnlyCollection<IMessage>> messages = before == 0
                ? channel.GetMessagesAsync(limit: 100, options: request)
                : channel.GetMessagesAsync(before, Direction.Before, limit: 100, options: request);

            IMessage[] page = (await messages.FlattenAsync())
                .ToArray();

            if (page.Length == 0)
                break;

            foreach (IMessage message in page)
            {
                if (!OrderMessage.Matches(message, order))
                    continue;

                if (found != 0)
                    throw new InvalidDataException("Ambiguous Order 02 receipt.");

                found = message.Id;
            }

            before = page
                .Min(message => message.Id);
        } while (before > order.After);

        return found != 0 ? found : throw new InvalidDataException("No Order 02 receipt. Do not resend.");
    }

    private bool ReadyToProclaim(ulong guild) =>
        guild == Proclamation.Guild
        && ProductionReady
        && client.GetGuild(Proclamation.Guild) is { IsConnected: true };

    private async Task ProclaimAsync(CrabSettings settings, ILogger log, CancellationToken ct)
    {
        if (settings.Proclamation is null || !ReadyToProclaim(settings.GuildId))
            return;

        try
        {
            Proclamation order = Proclamation.Read(settings.Proclamation);

            if (File.Exists(OrderSignal.Path))
            {
                string signal = await File.ReadAllTextAsync(OrderSignal.Path, ct);

                if (signal.StartsWith("verify ", StringComparison.Ordinal))
                {
                    File.Delete(OrderSignal.Path);
                    await VerifyReceiptAsync(order, signal, log, ct);
                    return;
                }

                order = await ApplySignalAsync(order, settings.GameplayChannel, signal, ct);
                File.Delete(OrderSignal.Path);
            }

            if (order.State is Proclamation.Stage.Released or Proclamation.Stage.Attempting)
                await DeliverOrderAsync(order, log, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // Never repeat an uncertain send or block normal boards on a missing historical receipt.
            log.Warning("Order 02 needs reconciliation ({FailureType})", error.GetType().Name);
        }
    }

    private async Task VerifyReceiptAsync(Proclamation order, string signal, ILogger log, CancellationToken ct)
    {
        if (order.State != Proclamation.Stage.Verified
            || !string.Equals(signal, "verify " + order.Channel.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            log.Information("Order 02 readback unavailable for the requested channel, state {State}", order.State);
            return;
        }

        RequestOptions request = new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit };
        ITextChannel channel = await GameplayAsync(order, request);
        await VerifyOrderAsync(channel, order.Message, order, request, log, ct);
    }

    private async Task<Proclamation> ApplySignalAsync(Proclamation order, ulong gameplay, string signal, CancellationToken ct)
    {
        if (!signal.StartsWith("release ", StringComparison.Ordinal)
            || !ulong.TryParse(signal.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out ulong channel))
            return order;

        Proclamation released = order.Release(channel, gameplay);

        if (released != order)
            await game.SaveProclamationAsync(order, released, ct);

        return released;
    }

    private async Task<ITextChannel> GameplayAsync(Proclamation order, RequestOptions request)
    {
        if (await client.Rest.GetChannelAsync(order.Channel, request) is not ITextChannel channel
            || channel.GuildId != Proclamation.Guild
            || channel.Id != order.Channel
            || channel.GetChannelType() != ChannelType.Text)
            throw new InvalidOperationException("Wrong proclamation destination.");

        return channel;
    }

    private async Task DeliverOrderAsync(Proclamation order, ILogger log, CancellationToken ct)
    {
        RequestOptions request = new RequestOptions { CancelToken = ct, RetryMode = RetryMode.RetryRatelimit };
        ITextChannel channel = await GameplayAsync(order, request);
        ulong id;

        if (order.State == Proclamation.Stage.Released)
        {
            IEnumerable<IMessage> latest = await channel.GetMessagesAsync(limit: 1, options: request)
                .FlattenAsync();

            Proclamation attempt = order.Begin(latest.FirstOrDefault()?.Id ?? 0, Random.Shared.Next(minValue: 1, int.MaxValue));
            MessageComponent components = OrderMessage.Build(attempt.Marker);
            await game.SaveProclamationAsync(order, attempt, ct);
            order = attempt;

            IUserMessage sent = await channel.SendMessageAsync(
                components: components,
                flags: MessageFlags.ComponentsV2 | MessageFlags.SuppressNotification,
                allowedMentions: AllowedMentions.None,
                options: request);

            id = sent.Id;
        }
        else
            id = await FindOrderAsync(channel, order, request);

        await VerifyOrderAsync(channel, id, order, request, log, ct);
    }

    private async Task VerifyOrderAsync(ITextChannel channel, ulong id, Proclamation order, RequestOptions request, ILogger log, CancellationToken ct)
    {
        // Force a fresh REST read even after a successful send. Verification requests are read-only.
        IMessage? actual = await channel.GetMessageAsync(id, options: request);

        if (actual is null || actual.Id != id || !OrderMessage.Matches(actual, order))
            throw new InvalidDataException("Order 02 readback mismatch.");

        if (order.State == Proclamation.Stage.Attempting)
            await game.SaveProclamationAsync(order, order.Confirm(id), ct);

        log.Information(
            "Order 02 verified by full text readback for author {BotId} in {ChannelId}, marker {Marker}, message {MessageId}",
            actual.Author.Id,
            channel.Id,
            order.Marker,
            id);
    }
}