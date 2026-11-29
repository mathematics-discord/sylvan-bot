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

            if (!_open.TryAdd((guild, number), (owner, interaction, now.AddMinutes(15))))
                throw new BotCommandException("A moderator already has this ticket open for editing. Try again after they finish.");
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
        {
            if (_open.TryGetValue((guild, number), out (ulong Owner, ulong Interaction, DateTimeOffset? Expires) editor)
                && editor.Interaction == interaction)
                _open.Remove((guild, number));
        }
    }
}