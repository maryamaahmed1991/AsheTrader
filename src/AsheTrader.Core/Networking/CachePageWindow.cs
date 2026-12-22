namespace AsheTrader.Core.Networking;

/// <summary>One shared budget for background ledger, inventory and search pages on a LAN connection.</summary>
public sealed class CachePageWindow
{
    // Two peers can have pages and receipts in flight simultaneously. Keep the
    // majority of the 32-message receive queue available for interactive traffic.
    // Reserve a share for each stream so a large search cannot starve the
    // automatic inventory snapshot or a ledger catch-up on a high-latency link.
    public const int PerStream = 3;
    private readonly Dictionary<Guid, (string Kind, long At)> outstanding = [];
    private readonly Queue<Guid> receipts = [];

    public void Reset() { outstanding.Clear(); receipts.Clear(); }
    public void QueueReceipt(Guid id)
    {
        if (receipts.Count < 3 * PerStream) receipts.Enqueue(id);
    }
    public bool HasReceipts => receipts.Count != 0;
    public Guid TakeReceipt() => receipts.Dequeue();

    public bool CanSend(string kind, long now)
    {
        var count = 0;
        Guid? expired = null;
        foreach (var (id, page) in outstanding)
        {
            if (page.Kind != kind) continue;
            if (now - page.At >= 15_000) expired = id;
            count++;
        }
        // Release one slot for a lost receipt. Other streams retain their limits.
        if (expired.HasValue) return outstanding.Remove(expired.Value);
        return count < PerStream;
    }

    public void Sent(string kind, Guid id, long now)
    {
        if (kind is not ("inventory-sync-result" or "item-search-result" or "ledger-page") ||
            id == Guid.Empty || !CanSend(kind, now) || !outstanding.TryAdd(id, (kind, now)))
            throw new InvalidOperationException("Invalid cache page window.");
    }

    public void Acknowledge(Guid id) => outstanding.Remove(id);
}
