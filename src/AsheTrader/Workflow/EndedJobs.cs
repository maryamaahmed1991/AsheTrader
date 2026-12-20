using AsheTrader.Core;
using AsheTrader.Core.Store;
using Newtonsoft.Json;

namespace AsheTrader.Workflow;

public sealed record EndJobRequest(Guid RunId, Guid JobId, Guid PeerId, Guid[] Commands);
internal sealed class EndedJobRecord
{
    public EndJobRequest Request { get; set; } = null!;
    public Guid Caller { get; set; }
    public bool Outgoing { get; set; }
    public bool Acknowledged { get; set; }
    public bool CloudDelivery { get; set; }
    public CoordinatorRun? Audit { get; set; }
}

public sealed partial class WorkflowService
{
    private readonly Dictionary<Guid, (SettingsFileStore File, EndedJobRecord Record)> endedJobs = [];
    private readonly HashSet<Guid> cancelledCommands = [];
    private readonly HashSet<Guid> endedCloudJobs = [];
    private long nextEndSignal;
    public bool WaitingForEndStop => endedJobs.Values.Any(e => e.Record.Outgoing && !e.Record.Acknowledged);

    private void InitializeEndedJobs()
    {
        var directory = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "ended-transfers");
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            {
                var file = new SettingsFileStore(path);
                var record = Decode<EndedJobRecord>(file.Load() ?? "null");
                ValidateEndRequest(record.Request);
                if (Path.GetFileNameWithoutExtension(path) != record.Request.RunId.ToString("N")) throw new InvalidDataException("Ended job identity mismatch.");
                endedJobs.Add(record.Request.RunId, (file, record));
                cancelledCommands.UnionWith(record.Request.Commands);
                if (record.CloudDelivery) RememberCloudJobEnd(record);
                // The end intent is durable before the main run checkpoint. Recover that
                // terminal state if the process stopped between those two writes.
                if (record.Outgoing && record.Audit is { EndedByUser: true, Step: CoordinatorStep.Finished } audit
                    && Run?.RunId == record.Request.RunId) Run = Clone(audit);
            }
        }
        catch (Exception e) { journalHealthy = false; error = "Ended-job history could not be read: " + e.Message; }
    }

    private static void ValidateEndRequest(EndJobRequest request)
    {
        if (request == null || request.RunId == Guid.Empty || request.JobId == Guid.Empty || request.PeerId == Guid.Empty
            || request.Commands == null || request.Commands.Length > 32 || request.Commands.Any(id => id == Guid.Empty))
            throw new InvalidDataException("Invalid ended-job stop request.");
    }

    private void SaveEndedJob(EndedJobRecord record)
    {
        if (!endedJobs.TryGetValue(record.Request.RunId, out var entry))
        {
            var file = new SettingsFileStore(Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "ended-transfers", $"{record.Request.RunId:N}.json"));
            if (file.Load() != null) throw new IOException("The ended-job archive changed in another client.");
            entry = (file, record);
        }
        if (!entry.File.TrySave(JsonConvert.SerializeObject(record), out var failure))
        { journalHealthy = false; throw new IOException(failure); }
        endedJobs[record.Request.RunId] = (entry.File, record);
        cancelledCommands.UnionWith(record.Request.Commands);
        if (record.CloudDelivery) RememberCloudJobEnd(record);
    }

    private void RememberCloudJobEnd(EndedJobRecord record)
    {
        endedCloudJobs.Add(record.Request.JobId);
        cancelledCommands.UnionWith(workerRecords.Values.Where(w => w.Command.JobId == record.Request.JobId).Select(w => w.Command.Id));
    }

    partial void StopAndArchiveEndedJob(CoordinatorRun run)
    {
        // A hosted request has its own recipient. A disconnected relay must never
        // fall back to the user's ordinary paired PC for the stop acknowledgment.
        var delivery = friendOrder ?? plugin.Friends.Active;
        var other = delivery != null && delivery.Id == run.FriendRequestId && delivery.HostPeer == Settings.PeerId
            ? delivery.GuestPeer : RemoteRoster?.PeerId ?? Settings.ExpectedRemotePeerId ?? Guid.Empty;
        var ids = run.Pending.Select(p => p.Command.Id).Concat(run.CompletionCommands.Select(p => p.Command.Id))
            .Concat(activeWorker?.Command.JobId != run.Job.Definition.Id ? [] : new[] { activeWorker.Command.Id }).Distinct().ToArray();
        var record = new EndedJobRecord
        {
            Request = new(run.RunId, run.Job.Definition.Id, other == Guid.Empty ? Settings.PeerId : other, ids),
            Caller = Settings.PeerId, Outgoing = true, Acknowledged = other == Guid.Empty || ids.Length == 0, Audit = Clone(run),
            CloudDelivery = delivery?.Id == run.FriendRequestId && delivery?.HostPeer == Settings.PeerId,
        };
        try { SaveEndedJob(record); } // Preserve uncertainty, never manufacture a "no transfer" outcome.
        finally { StopEndedCommands(record.Request); }
        CancelWaitingTransfer();
        plugin.CompletionHandoff.Cancel(); CancelCompletionHandoff();
        SuspendSchedules("Job ended by user.");
        StopEndedCommands(record.Request);
        nextEndSignal = 0;
        UpdateEndedJobs();
    }

    private bool TryGetEndedFriendStop(FriendOrder order, out EndedJobRecord record)
    {
        record = null!;
        if (Run is not { } run || !endedJobs.TryGetValue(run.RunId, out var entry)) return false;
        var candidate = entry.Record;
        if (!FriendDeliveryCleanupPolicy.IsMatchingStopArchive(order, Settings.PeerId, EndedFriendIdentity(run),
                candidate.Request.RunId, candidate.Request.JobId, candidate.Caller, candidate.Outgoing,
                candidate.Audit is { } audit ? EndedFriendIdentity(audit) : null)) return false;
        record = candidate;
        return true;
    }

    public void ValidateEndedFriendDeliveryCleanup(FriendOrder order) => _ = ValidatedEndedFriendStop(order);

    private EndedJobRecord ValidatedEndedFriendStop(FriendOrder order)
    {
        if (!TryGetEndedFriendStop(order, out var record) || Run is not { } run)
            throw new InvalidDataException("The ended delivery has no matching durable stop record. Preserve diagnostics before continuing.");
        if (record.Request.PeerId == order.GuestPeer) return record;
        var peers = run.Pending.Concat(run.CompletionCommands)
            .Concat(record.Audit!.Pending).Concat(record.Audit.CompletionCommands).Select(p => p.PeerId);
        if (!FriendDeliveryCleanupPolicy.CanCorrectStopTarget(order, Settings.PeerId, EndedFriendIdentity(run),
                true, record.Acknowledged, record.Request.PeerId, peers))
            throw new InvalidDataException("The ended delivery's saved stop target conflicts with its recipient. Preserve diagnostics before continuing.");
        return record;
    }

    private void PrepareEndedFriendStop(FriendOrder order)
    {
        var record = ValidatedEndedFriendStop(order);
        if (record.Request.PeerId == order.GuestPeer) return;
        var run = Run!;
        // Older versions could record the ordinary pairing target after a hosted
        // disconnect. Matching journal and server-order identities permit repair
        // of the target only; the recipient must still acknowledge stopping.
        var previousTarget = record.Request.PeerId;
        var repaired = new EndedJobRecord
        {
            Request = record.Request with { PeerId = order.GuestPeer }, Caller = record.Caller,
            Outgoing = record.Outgoing, Acknowledged = false, Audit = record.Audit, CloudDelivery = record.CloudDelivery,
        };
        SaveEndedJob(repaired);
        nextEndSignal = 0;
        RecordDiagnostic($"Corrected ended friend request stop target; request={order.Id}; run={run.RunId}; previousPeer={previousTarget}; recipientPeer={order.GuestPeer}; acknowledgmentRequired=True");
    }

    private void StopEndedCommands(EndJobRequest request)
    {
        if (activeWorker == null || !request.Commands.Contains(activeWorker.Command.Id)) return;
        plugin.Trader.Stop();
        executor.Stop("Job ended by user. Remaining work cancelled; any uncertain outcome is retained for history.");
        if (activeWorker?.Command.Kind == WorkerCommandKind.PauseAutoRetainer)
            CompleteWorker(new() { CommandId = activeWorker.Command.Id, Error = "Job ended by user." });
    }

    private void ReceiveEndJob(EndJobRequest request, Guid caller, bool viaCloud = false)
    {
        ValidateEndRequest(request);
        if (request.PeerId != Settings.PeerId || friendOrder != null && request.JobId != friendOrder.Id)
            throw new InvalidDataException("End request does not belong to this client or friend delivery.");
        foreach (var id in request.Commands)
            if (workerRecords.TryGetValue(id, out var worker) && worker.Command.JobId != request.JobId)
                throw new InvalidDataException("End request includes another job's operation.");
        if (endedJobs.TryGetValue(request.RunId, out var old))
        {
            if (old.Record.Outgoing || old.Record.Caller != caller || old.Record.Request.JobId != request.JobId
                || old.Record.Request.PeerId != request.PeerId || !old.Record.Request.Commands.ToHashSet().SetEquals(request.Commands)) throw new InvalidDataException("Conflicting end request.");
            if (viaCloud && !old.Record.CloudDelivery) { old.Record.CloudDelivery = true; SaveEndedJob(old.Record); }
            if (old.Record.Acknowledged) { if (HasAcceptedConnection && acceptedPeerId == caller) Send("job-ended", request.RunId); return; }
        }
        else SaveEndedJob(new() { Request = request, Caller = caller, CloudDelivery = viaCloud });
        StopEndedCommands(request);
        if (!viaCloud || friendOrder?.Id == request.JobId) plugin.CompletionHandoff.Cancel();
        nextEndSignal = 0;
    }

    private void UpdateEndedJobs()
    {
        if (Environment.TickCount64 < nextEndSignal) return;
        nextEndSignal = Environment.TickCount64 + 500;
        foreach (var (_, record) in endedJobs.Values.ToArray())
        {
            if (record.Acknowledged) continue;
            StopEndedCommands(record.Request);
            if (record.Outgoing)
            {
                if (Connected && RemoteRoster?.PeerId == record.Request.PeerId)
                {
                    if (RemoteRoster.ProtocolVersion >= 7) Send("end-job", record.Request);
                    else Send("pause", new { }); // End locally now; update the other client before a new job starts.
                }
            }
            else if (activeWorker == null && !executor.IsBusy && !plugin.Trader.IsRunning)
            {
                record.Acknowledged = true; SaveEndedJob(record);
                if (Connected && acceptedPeerId == record.Caller) Send("job-ended", record.Request.RunId);
            }
        }
    }

    private void AcceptJobEnded(Guid id)
    {
        if (!endedJobs.TryGetValue(id, out var entry) || !entry.Record.Outgoing || entry.Record.Request.PeerId != acceptedPeerId) return;
        if (entry.Record.Acknowledged) return;
        entry.Record.Acknowledged = true; SaveEndedJob(entry.Record);
        RecordDiagnostic($"Ended job stopped on both clients; run={id}. A new job reads stock afresh; the old job will not resume.");
    }
}
