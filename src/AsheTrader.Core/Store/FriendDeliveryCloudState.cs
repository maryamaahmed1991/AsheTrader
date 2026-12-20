namespace AsheTrader.Core.Store;

/// <summary>Durable local outbox. A stop intent is monotonic for one order.</summary>
public sealed class FriendDeliveryCloudState
{
    public Guid OrderId { get; set; }
    public bool StopRequested { get; set; }
    public long Sequence { get; set; }
    public FriendDeliveryCheckpoint? PendingProgress { get; set; }

    public void Observe(FriendOrder order, FriendDeliveryControl control, Guid localPeer, Guid? localRun)
    {
        Validate(order, control, localPeer, localRun);
        if (OrderId != order.Id) throw new InvalidDataException("Saved delivery control belongs to another order.");
        StopRequested |= control.StopRequestedAt.HasValue;
        Sequence = Math.Max(Sequence, control.Progress?.Sequence ?? 0);
        if (PendingProgress is { } pending && control.Progress is { } published && published.Sequence >= pending.Sequence)
        {
            if (published.Sequence == pending.Sequence && (published.Receipt != pending.Receipt || published.HasUncertain != pending.HasUncertain))
                throw new InvalidDataException("The saved delivery checkpoint conflicts with its published revision.");
            PendingProgress = null;
        }
    }

    public static void Validate(FriendOrder order, FriendDeliveryControl control, Guid localPeer, Guid? localRun)
    {
        if (order.Id == Guid.Empty || control.OrderId != order.Id || localPeer == Guid.Empty
            || localPeer != order.HostPeer && localPeer != order.GuestPeer || order.HostPeer == order.GuestPeer
            || control.State is not ("queued" or "active" or "completed" or "cancelled"))
            throw new InvalidDataException("The saved delivery state does not belong to this client and order.");
        if (control.RunId.HasValue != control.JobId.HasValue || control.RunId == Guid.Empty
            || control.JobId.HasValue && control.JobId != order.Id
            || localPeer == order.HostPeer && localRun.HasValue && control.RunId.HasValue && localRun != control.RunId)
            throw new InvalidDataException("The saved delivery run does not match its local journal.");
        if (control.Stop is { } stop && (!control.StopRequestedAt.HasValue || stop.RunId != control.RunId
            || stop.JobId != order.Id || stop.PeerId != order.GuestPeer || stop.Commands == null
            || stop.Commands.Length > 32 || stop.Commands.Any(id => id == Guid.Empty)))
            throw new InvalidDataException("The saved delivery stop does not match its participants and run.");
        if ((control.HostStoppedAt.HasValue || control.GuestStoppedAt.HasValue) && control.Stop == null)
            throw new InvalidDataException("A delivery stop acknowledgment has no bound stop record.");
        if (control.Progress is { } progress && (!control.RunId.HasValue || progress.Sequence <= 0
            || string.IsNullOrEmpty(progress.Receipt) || progress.Receipt.Length > 262144))
            throw new InvalidDataException("Invalid published delivery checkpoint.");
        if (control.Events == null || control.Events.Length > 40)
            throw new InvalidDataException("Invalid delivery history.");
    }
}
