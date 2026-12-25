namespace SylvanBot.Features.SylvanMail;

internal sealed class SylvanMailInboundIds
{
    private readonly Queue<ulong> _order = [];
    private readonly HashSet<ulong> _ids = [];

    public bool Remember(ulong id)
    {
        lock (_order)
        {
            if (!_ids.Add(id))
                return false;

            _order.Enqueue(id);

            if (_order.Count > 1024)
                _ids.Remove(_order.Dequeue());

            return true;
        }
    }
}