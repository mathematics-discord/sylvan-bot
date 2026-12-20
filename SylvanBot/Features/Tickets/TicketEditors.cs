namespace SylvanBot.Features.Tickets;

public sealed class TicketEditors(TimeProvider clock)
{
    private readonly Dictionary<(ulong Guild, long Number), (ulong Owner, ulong Interaction, DateTimeOffset? Expires)> _open = [];

    public async Task OpenAsync(ulong guild, long number, ulong owner, ulong interaction, Func<Task> show)
    {
        lock (_open)
        {
            DateTimeOffset now = clock.GetUtcNow();

            (ulong Guild, long Number)[] expiredTickets = _open
                .Where(entry => entry.Value.Expires <= now)
                .Select(entry => entry.Key)
                .ToArray();

            foreach ((ulong Guild, long Number) expired in expiredTickets)
                _open.Remove(expired);

            if (_open.TryGetValue((guild, number), out (ulong Owner, ulong Interaction, DateTimeOffset? Expires) current)
                && current.Owner != owner)
                throw new BotCommandException(
                    current.Expires is { } expires
                        ? $"<@{current.Owner}> has this ticket open for editing. It unlocks <t:{expires.ToUnixTimeSeconds()}:R> if they don't save."
                        : $"<@{current.Owner}> is saving changes to this ticket. Try again in a moment.");

            _open[(guild, number)] = (owner, interaction, now.AddMinutes(15));
        }

        try
        {
            await show();
        }
        catch
        {
            Release(guild, number, interaction);
            throw;
        }
    }

    public async Task SubmitAsync(ulong guild, long number, ulong owner, ulong interaction, Func<Task> submit)
    {
        lock (_open)
        {
            if (!_open.TryGetValue((guild, number), out (ulong Owner, ulong Interaction, DateTimeOffset? Expires) editor)
                || editor.Owner != owner
                || editor.Interaction != interaction
                || editor.Expires is not { } expires
                || expires <= clock.GetUtcNow())
                throw new BotCommandException("This editor is no longer available. Reopen the ticket before saving.");

            _open[(guild, number)] = (owner, interaction, null);
        }

        try
        {
            await submit();
        }
        finally
        {
            Release(guild, number, interaction);
        }
    }

    private void Release(ulong guild, long number, ulong interaction)
    {
        lock (_open)
            if (_open.TryGetValue((guild, number), out (ulong Owner, ulong Interaction, DateTimeOffset? Expires) editor)
                && editor.Interaction == interaction)
                _open.Remove((guild, number));
    }
}