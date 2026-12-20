using AsheTrader.Core.Store;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    public long DeliveryJournalRevision { get; private set; }

    public bool CanConfirmFriendDeliveryNotStarted(FriendOrder order) => journalHealthy
        && Settings.PeerId == order.HostPeer && Run?.FriendRequestId != order.Id
        && !workerRecords.Values.Any(w => w.Command.JobId == order.Id);

    public void StopCloudDeliveryLocally(FriendOrder order)
    {
        if (Settings.PeerId != order.HostPeer && Settings.PeerId != order.GuestPeer)
            throw new InvalidDataException("This delivery belongs to another client.");
        if (Settings.PeerId == order.HostPeer && Run is { } run && run.FriendRequestId == order.Id)
        {
            if (run.Step != CoordinatorStep.Finished) EndPausedJob();
            else if (!run.EndedByUser)
            {
                // A stop can arrive between the last committed trade and the AR handoff.
                // Keep every confirmed quantity; cancel only remaining actions.
                run.EndedByUser = true; run.CompletedNormally = false; run.Paused = true;
                run.Status = "Delivery ended. Confirmed quantities are retained for its receipt.";
                run.HistoryNotes.Add(new(DateTimeOffset.UtcNow, run.Status));
                try { StopAndArchiveEndedJob(run); } finally { SaveRun(); }
            }
        }
        if (activeWorker?.Command.JobId == order.Id)
        {
            plugin.Trader.Stop();
            executor.Stop("Delivery ended through its saved store status. Uncertain movements remain in history.");
            if (activeWorker?.Command.Kind == WorkerCommandKind.PauseAutoRetainer)
                CompleteWorker(new() { CommandId = activeWorker.Command.Id, Error = "Delivery ended." });
        }
        if (friendOrder?.Id == order.Id)
        { plugin.CompletionHandoff.Cancel(); CancelCompletionHandoff(); }
    }

    public FriendDeliveryStop? CloudDeliveryStop(FriendOrder order)
    {
        if (!IsEndedFriendDelivery(order)) return null;
        PrepareEndedFriendStop(order);
        var request = ValidatedEndedFriendStop(order).Request;
        return new(request.RunId, request.JobId, request.PeerId, request.Commands);
    }

    public void ApplyCloudDeliveryStop(FriendOrder order, FriendDeliveryControl control)
    {
        FriendDeliveryCloudState.Validate(order, control, Settings.PeerId,
            Run?.FriendRequestId == order.Id ? Run.RunId : null);
        if (!control.StopRequestedAt.HasValue) return;
        StopCloudDeliveryLocally(order);
        if (control.Stop is not { } stop) return;
        if (Settings.PeerId == order.GuestPeer)
            ReceiveEndJob(new(stop.RunId, stop.JobId, stop.PeerId, stop.Commands), order.HostPeer, true);
        else if (control.GuestStoppedAt.HasValue)
        {
            // A crash after server settlement can leave the local order uncleared.
            // Validate the original ended run even when the refreshed order is terminal.
            var record = ValidatedEndedFriendStop(order with { State = "active" });
            if (record.Request.RunId != stop.RunId || !record.Request.Commands.ToHashSet().SetEquals(stop.Commands))
                throw new InvalidDataException("The cloud stop acknowledgment belongs to a different stop manifest.");
            if (!record.Acknowledged)
            {
                record.Acknowledged = true; SaveEndedJob(record);
                RecordDiagnostic($"Store confirmed the recipient stopped delivery={order.Id}; run={stop.RunId}.");
            }
        }
    }

    public bool CloudDeliveryLocallyStopped(FriendOrder order, FriendDeliveryControl control)
    {
        if (!FriendWorkerIdle || control.Stop is not { } stop) return false;
        if (Settings.PeerId == order.HostPeer)
            return IsEndedFriendDelivery(order) && Run!.RunId == stop.RunId;
        return Settings.PeerId == order.GuestPeer && endedJobs.TryGetValue(stop.RunId, out var saved)
            && !saved.Record.Outgoing && saved.Record.Caller == order.HostPeer
            && saved.Record.Request.JobId == order.Id && saved.Record.Acknowledged;
    }
}
