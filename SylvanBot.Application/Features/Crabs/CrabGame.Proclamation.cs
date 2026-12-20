using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Application.Features.Crabs;

public sealed partial class CrabGame
{
    /// <summary>
    /// Advances the original Order 02 receipt under the same writer as channel changes.
    /// Any interrupted commit is recovered by reading the durable state on the next pass.
    /// </summary>
    /// <param name="observed">Last state read by the serial publisher.</param>
    /// <param name="next">Proposed release, send reservation or verified receipt.</param>
    /// <param name="ct">Shutdown cancellation.</param>
    public async Task SaveProclamationAsync(Proclamation observed, Proclamation next, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);
        try
        {
            await using BotDbContext db = await contexts.CreateDbContextAsync(ct);
            CrabSettings settings = await db.CrabSettings
                .SingleAsync(row => row.GuildId == Proclamation.Guild && row.ActVersion == 2, ct);

            if (settings.Proclamation is null || Proclamation.Read(settings.Proclamation) != observed)
                throw new InvalidOperationException("Order 02 obligation missing or changed.");

            Proclamation allowed = observed.State switch
            {
                Proclamation.Stage.Pending => observed.Release(next.Channel, settings.GameplayChannel),
                Proclamation.Stage.Released when observed.Channel == settings.GameplayChannel => observed.Begin(next.After, next.Marker),
                Proclamation.Stage.Attempting => observed.Confirm(next.Message),
                _ => throw new InvalidOperationException("Order 02 cannot advance."),
            };

            if (next != allowed || next == observed)
                throw new InvalidOperationException("Invalid Order 02 transition.");

            settings.Proclamation = next.Write();
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _writer.Release();
        }
    }
}
