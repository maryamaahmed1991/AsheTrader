namespace AsheTrader.Core.Store;

/// <summary>The durable identities needed to close an ended hosted delivery.</summary>
public readonly record struct EndedFriendRunIdentity(Guid RunId, Guid JobId, Guid? FriendRequestId,
    Guid? OccurrenceId, bool Finished, bool EndedByUser, bool CompletedNormally);

public static class FriendDeliveryCleanupPolicy
{
    public static bool IsEndedSupplierRun(FriendOrder order, Guid localPeer, EndedFriendRunIdentity run) =>
        localPeer != Guid.Empty && order.Id != Guid.Empty && order.HostPeer == localPeer
        && order.GuestPeer != Guid.Empty && order.GuestPeer != localPeer && order.State == "active"
        && run.RunId != Guid.Empty && run.JobId == order.Id && run.FriendRequestId == order.Id
        && run.OccurrenceId == order.Id && run.Finished && run.EndedByUser && !run.CompletedNormally;

    public static bool IsMatchingStopArchive(FriendOrder order, Guid localPeer, EndedFriendRunIdentity run,
        Guid archiveRunId, Guid archiveJobId, Guid archiveCaller, bool outgoing, EndedFriendRunIdentity? audit) =>
        IsEndedSupplierRun(order, localPeer, run) && outgoing && archiveCaller == localPeer
        && archiveRunId == run.RunId && archiveJobId == run.JobId && audit == run;

    public static bool CanRestoreTransport(FriendOrder order, Guid localPeer, EndedFriendRunIdentity run,
        bool localIdle, bool matchingArchive, bool unrelatedStopPending) =>
        IsEndedSupplierRun(order, localPeer, run) && localIdle && matchingArchive && !unrelatedStopPending;

    public static bool CanCorrectStopTarget(FriendOrder order, Guid localPeer, EndedFriendRunIdentity run,
        bool matchingArchive, bool acknowledged, Guid previousTarget, IEnumerable<Guid> durableCommandPeers) =>
        IsEndedSupplierRun(order, localPeer, run) && matchingArchive && !acknowledged
        && previousTarget != Guid.Empty && previousTarget != order.GuestPeer
        && durableCommandPeers.All(peer => peer == localPeer || peer == order.GuestPeer);
}
