using AsheTrader.Core;
using Newtonsoft.Json;

namespace AsheTrader.Workflow;

public sealed record EndJobRequest(Guid RunId, Guid JobId, Guid PeerId, Guid[] Commands);
internal sealed class EndedJobRecord
{
    public EndJobRequest Request { get; set; } = null!;
    public Guid Caller { get; set; }
    public bool Outgoing { get; set; }
    public bool Acknowledged { get; set; }
    public CoordinatorRun? Audit { get; set; }
}

public sealed partial class WorkflowService
{
    private readonly Dictionary<Guid, (SettingsFileStore File, EndedJobRecord Record)> endedJobs = [];
    private readonly HashSet<Guid> cancelledCommands = [];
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
    }

    partial void StopAndArchiveEndedJob(CoordinatorRun run)
    {
        var other = RemoteRoster?.PeerId ?? Settings.ExpectedRemotePeerId ?? Guid.Empty;
        var ids = run.Pending.Select(p => p.Command.Id).Concat(run.CompletionCommands.Select(p => p.Command.Id))
            .Concat(activeWorker?.Command.JobId != run.Job.Definition.Id ? [] : new[] { activeWorker.Command.Id }).Distinct().ToArray();
        var record = new EndedJobRecord
        {
            Request = new(run.RunId, run.Job.Definition.Id, other == Guid.Empty ? Settings.PeerId : other, ids),
            Caller = Settings.PeerId, Outgoing = true, Acknowledged = other == Guid.Empty || ids.Length == 0, Audit = Clone(run),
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

    private void StopEndedCommands(EndJobRequest request)
    {
        if (activeWorker == null || !request.Commands.Contains(activeWorker.Command.Id)) return;
        plugin.Trader.Stop();
        executor.Stop("Job ended by user. Remaining work cancelled; any uncertain outcome is retained for history.");
        if (activeWorker?.Command.Kind == WorkerCommandKind.PauseAutoRetainer)
            CompleteWorker(new() { CommandId = activeWorker.Command.Id, Error = "Job ended by user." });
    }

    private void ReceiveEndJob(EndJobRequest request, Guid caller)
    {
        ValidateEndRequest(request);
        if (request.PeerId != Settings.PeerId || friendOrder != null && request.JobId != friendOrder.Id)
            throw new InvalidDataException("End request does not belong to this client or friend delivery.");
        foreach (var id in request.Commands)
            if (workerRecords.TryGetValue(id, out var worker) && worker.Command.JobId != request.JobId)
                throw new InvalidDataException("End request includes another job's operation.");
        if (endedJobs.TryGetValue(request.RunId, out var old))
        {
            if (old.Record.Outgoing || old.Record.Caller != caller || JsonConvert.SerializeObject(old.Record.Request) != JsonConvert.SerializeObject(request)) throw new InvalidDataException("Conflicting end request.");
            if (old.Record.Acknowledged) { Send("job-ended", request.RunId); return; }
        }
        else SaveEndedJob(new() { Request = request, Caller = caller });
        StopEndedCommands(request);
        plugin.CompletionHandoff.Cancel();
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
        entry.Record.Acknowledged = true; SaveEndedJob(entry.Record);
        RecordDiagnostic($"Ended job stopped on both clients; run={id}. A new job reads stock afresh; the old job will not resume.");
    }
}
