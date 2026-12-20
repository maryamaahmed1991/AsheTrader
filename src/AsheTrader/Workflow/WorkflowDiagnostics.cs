using System.Text;
using AsheTrader.Core.Diagnostics;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    private readonly WorkflowTrace diagnosticTrace = new();

    public void RecordActivity(string message)
    {
        try { diagnosticTrace.Add("Activity", message); }
        catch { }
    }

    public void RecordTradeDiagnostic(string message) => RecordDiagnostic("trade " + message);

    internal void RecordDiagnostic(string message)
    {
        // Diagnostics must never interrupt gameplay or change an operation's outcome.
        try
        {
            diagnosticTrace.Add("Workflow", message);
            Plugin.Log.Information($"[WorkflowTrace] {message}");
        }
        catch { }
    }

    /// <summary>Capture game state on the framework thread; the UI copies the returned text on its own thread.</summary>
    public string CaptureDiagnosticReport()
    {
        try { return BuildDiagnosticReport(); }
        catch (Exception ex)
        {
            diagnosticTrace.Add("CaptureError", $"Snapshot unavailable: {ex.GetType().Name}: {ex.Message}");
            return "Ashe's Trader diagnostics — snapshot capture failed; recent trace preserved.\n" + diagnosticTrace.ExportRecent(28000);
        }
    }

    private string BuildDiagnosticReport()
    {
        if (!Plugin.Framework.IsInFrameworkUpdateThread || Plugin.Framework.IsFrameworkUnloading)
            throw new InvalidOperationException("Capture diagnostics on the active framework thread.");
        executor.CaptureDiagnosticSnapshot("User requested diagnostic report");
        plugin.Trader.CaptureDiagnosticSnapshot("User requested diagnostic report");
        plugin.FuelQueue.CaptureDiagnosticSnapshot("User requested diagnostic report");
        var header = new WorkflowTrace(48, 2000);
        header.Add("Report", $"Ashe's Trader {typeof(Plugin).Assembly.GetName().Version}; format 12; timestamps UTC; this PC only");
        header.Add("Session", $"Role={(IsHost ? "coordinator" : "worker")}; connected={Connected}; paired={HasAcceptedConnection}; remoteControl={Settings.AllowRemoteControl}; journalHealthy={journalHealthy}");
        header.Add("Client", $"peer={Settings.PeerId}; process={Environment.ProcessId}; sameComputer={Settings.SameComputer}; localCoordinators={LocalCoordinators.Count}; listeningPort={peer.BoundPort}");
        if (peer.TransportDiagnostics is { } transport) header.Add("Transport", transport);
        header.Add("Game", $"loggedIn={Plugin.ClientState.IsLoggedIn}; characterId={Plugin.PlayerState.ContentId}; territory={Plugin.ClientState.TerritoryType}; language={Plugin.ClientState.ClientLanguage}");
        header.Add("Status", Status);
        header.Add("AutoRetainerHandoff", plugin.CompletionHandoff.Status);
        if (plugin.Friends.Active is {} delivery)
        {
            header.Add("FriendDelivery", $"request={delivery.Id}; state={delivery.State}; supplying={plugin.Friends.Supplying}; connected={FriendDeliveryConnected}; reconnectNeeded={plugin.Friends.NeedsReconnect}; status={plugin.Friends.Status}; error={plugin.Friends.Error}");
            header.Add("FriendRecovery", $"automatic={plugin.Friends.AutomaticRecoveryEnabled}; userPaused={plugin.Friends.PausedByUser}; peerReady={remoteFriendRecoveryReady}; preparing={friendNeedsRecoveryPreparation}; attempts={friendResumeAttempts}; attention={plugin.Friends.RecoveryAttention}");
            header.Add("FriendCloud", plugin.Friends.CloudDiagnostics);
            header.Add("FriendConnection", $"hostedRequest={friendOrder?.Id}; transportConnected={Connected}; acceptedPeer={acceptedPeerId}; remoteRosterPeer={RemoteRoster?.PeerId}; expectedHost={delivery.HostPeer}; expectedGuest={delivery.GuestPeer}; finalizing={plugin.Friends.FinalizingDelivery}; waitReason={plugin.Friends.DeliveryWaitReason}");
        }
        header.Add("EndStops", $"waiting={WaitingForEndStop}; pending={endedJobs.Values.Count(e => !e.Record.Acknowledged)}");
        foreach (var entry in endedJobs.Values.Where(e => !e.Record.Acknowledged).Take(4))
        {
            var stopped = entry.Record;
            header.Add("EndStop", $"run={stopped.Request.RunId}; job={stopped.Request.JobId}; caller={stopped.Caller}; requestedPeer={stopped.Request.PeerId}; outgoing={stopped.Outgoing}; acknowledged={stopped.Acknowledged}; commands={stopped.Request.Commands.Length}; archivedFriendRequest={stopped.Audit?.FriendRequestId}; matchesCurrentRun={stopped.Request.RunId == Run?.RunId}");
        }
        if (plugin.Utilities.Run is { } utility)
            header.Add("Utilities", $"stage={utility.Stage}; index={utility.Index}/{utility.Entries.Count}; paused={utility.Paused}; enableARAfterCompletion={utility.EnableAutoRetainerAfterCompletion}; status={utility.Status}; error={plugin.Utilities.Error}");
        if (plugin.FuelQueue.Run is { } fuel)
        {
            header.Add("FuelQueue", $"id={fuel.Id}; stage={fuel.Stage}; index={fuel.Index}/{fuel.Entries.Count}; paused={fuel.Paused}; finished={fuel.Finished}; ending={fuel.EndRequested}; enableARAfterCompletion={fuel.EnableAutoRetainerAfterCompletion}; purchased={fuel.TotalPurchased}; deposited={fuel.TotalDeposited}; status={fuel.Status}");
            if (fuel.Index < fuel.Entries.Count)
            {
                var entry = fuel.Entries[fuel.Index];
                header.Add("FuelBuyer", $"character={entry.CharacterId}; FC={entry.FreeCompanyId}; world={entry.World}; caretaker={entry.UseCaretaker}; reserve={entry.CreditReserve}; keep={entry.KeepCarried}; remainingTarget={fuel.RemainingTarget?.ToString() ?? "exhaust credits"}");
                header.Add("FuelDestination", entry.UseCaretaker ? $"caretakerCity={entry.CaretakerCity}" : $"house={entry.HouseAddress}");
                if (plugin.Config.Characters.FirstOrDefault(character => character.ContentId == entry.CharacterId) is { } buyer)
                {
                    var access = plugin.FuelAccess.Assess(buyer, entry);
                    header.Add("FuelAccess", $"status={access.Status}; route={access.Kind}; observed={access.SnapshotObservedAtUtc:O}; reason={access.Reason}");
                }
            }
            if (fuel.PendingPurchase is { } purchase)
                header.Add("FuelPurchase", $"character={purchase.CharacterId}; FC={purchase.FreeCompanyId}; amount={purchase.Quantity}; bagsBefore={purchase.BagBefore}; creditsBefore={purchase.CreditsBefore}; unitPrice={purchase.UnitPrice}");
            if (fuel.CreditBudget is { } budget)
                header.Add("FuelBudget", $"FC={budget.FreeCompanyId}; baseline={budget.BaselineCredits}; acknowledgedCost={budget.AcknowledgedCost}; awaitingFreshShop={fuel.AwaitingCreditRefresh}");
            if (fuel.StorageCheckpoint is { } storage)
                header.Add("FuelDeposit", $"operation={storage.OperationId}; character={storage.CharacterId}; retainer={storage.RetainerId}; bagsBefore={storage.BagBeforeQuantity}; attempted={storage.AttemptedQuantity}; confirmedBefore={storage.ConfirmedMovedBefore}");
        }
        if (Run is { } run)
        {
            header.Add("Schedule", $"run={run.RunId}; occurrence={run.ScheduleOccurrenceId}; started={run.StartedAt:O}; ended={run.EndedAt:O}; schedulesPaused={SchedulesSuspended}; enabledSchedules={Schedules.Count(s => s.Enabled)}; claimedStart={HasInterruptedScheduledStart}; status={ScheduleStatus}");
            header.Add("Coordinator", $"job={run.Job.Definition.Id}; friendRequest={run.FriendRequestId}; step={run.Step}; paused={run.Paused}; endedByUser={run.EndedByUser}; itemIndex={run.ActiveItemIndex}; discoveryIndex={run.DiscoveryIndex}/{run.DiscoveryOrder.Count}; pending={run.Pending.Count}; enableARAfterCompletion={run.Job.EnableAutoRetainerAfterCompletion}; completedNormally={run.CompletedNormally}; handoffReplies={run.CompletionCommands.Count(p => p.Response != null)}/{run.CompletionCommands.Count}");
            if (run.VisitMode)
                header.Add("Visits", $"planningComplete={run.VisitPlanningComplete}; itemPlans={run.VisitItems.Count}; completedItems={run.CompletedItems.Count}; mixedBatchItems={run.VisitBatch?.Lines.Count ?? 0}");
            foreach (var item in run.VisitItems.Values)
                foreach (var cargo in item.PackedCargo.Where(c => c.Value > 0).Take(8))
                    header.Add("SaddlebagCargo", $"item={item.Definition.ItemId}; HQ={item.Definition.HighQuality}; character={cargo.Key}; quantity={cargo.Value}");
            if (run.Visit is { } visit)
            {
                header.Add("Visit", $"id={visit.Id}; sender={visit.SenderId}; receiver={visit.ReceiverId}; world={visit.Meeting.WorldId}; recovering={visit.Recovering}; replanRequested={visit.ReplanRequested}; senderStage={visit.Sender.Stage}/{visit.Sender.LineIndex}; receiverStage={visit.Receiver.Stage}/{visit.Receiver.LineIndex}");
                foreach (var line in visit.Lines.Take(8))
                    header.Add("VisitItem", $"index={line.ItemIndex}; allocation={line.AllocationId}; leg={line.LegIndex}; remaining={line.MaximumQuantity}; senderBags={line.SenderBagQuantity}; receiverCapacity={line.ReceiverBagCapacity}; receiverFreeSlots={line.ReceiverFreeBagSlots}");
            }
            header.Add("Discovery", $"skippedCharacters={run.SkippedCharacters.Count}; itemSkipReason={run.ItemSkipReason}");
            foreach (var skipped in run.SkippedCharacters.Take(4))
                header.Add("Skipped", $"character={skipped.Key}; reason={skipped.Value}");
            header.Add("Routing", $"meetingWorld={run.EffectiveMeeting?.WorldId ?? 0}; DC={run.MeetingDataCenterName}; pinned={run.MeetingPinned}; collectionStops={run.CollectionRoute?.Count ?? 0}; reason={run.MeetingReason}; relayDelivering={run.RelayFlushCharacterId?.ToString() ?? "none"}");
            if (run.Preparation is { } preparation)
            {
                header.Add("Preparation", $"recovering={preparation.Recovering}; replanRequested={preparation.ReplanRequested}");
                foreach (var participant in new[] { preparation.Sender, preparation.Receiver })
                    header.Add("Participant", $"character={participant.CharacterId}; peer={participant.PeerId}; stage={participant.Stage}; storageQuantity={participant.StorageQuantity}; storageItemIndex={participant.InventoryItemIndex?.ToString() ?? "active"}");
            }
            if (run.TradeRecovery is { } recovery)
                header.Add("AutomaticTally", $"round={recovery.RoundId}; transferred={recovery.Transferred?.ToString() ?? "undecided"}; tallies={recovery.Tallies.Count}; durableAcknowledgements={recovery.Acknowledgements.Count}; consecutiveEmptyTrades={run.ConsecutiveEmptyTrades}");
            foreach (var pending in run.Pending.Take(4))
            {
                header.Add("Pending", $"command={pending.Command.Id}; kind={pending.Command.Kind}/{pending.Command.Operation.Kind}; character={pending.Command.Operation.CharacterId}; item={pending.Command.Operation.ItemId}; HQ={pending.Command.Operation.HighQuality}; quantity={pending.Command.Operation.Quantity}; response={pending.Response?.Success.ToString() ?? "waiting"}; error={pending.Response?.Error ?? ""}");
                foreach (var item in pending.Command.TradeItems.Take(5))
                {
                    var evidence = pending.Response?.TradeItems.FirstOrDefault(value => value.ItemId == item.ItemId && value.HighQuality == item.HighQuality);
                    header.Add("TradeItem", $"command={pending.Command.Id}; item={item.ItemId}; HQ={item.HighQuality}; expected={item.Quantity}; verified={evidence?.Quantity}; before={evidence?.BeforeQuantity}; current={evidence?.CurrentQuantity}");
                }
                if (StorageReconciliation.IsStorage(pending.Command))
                    header.Add("StorageRecovery", $"command={pending.Command.Id}; responsePresent={pending.Response != null}; ambiguous={pending.Response?.Ambiguous}; operatorReviewed={pending.Response?.OperatorReviewed}; observationPresent={pending.Response?.Observation != null}; confirmedMoved={pending.Response?.Observation?.MovedQuantity}; bagAtStop={pending.Response?.Observation?.BagQuantity}; movementUncertain={pending.Response?.Observation?.MovementUncertain}; accountingApplied={pending.InventoryAdjustmentApplied}; reviewAccepted={StorageReconciliation.IsReviewed(pending.Response)}");
                if (pending.Command.Kind is WorkerCommandKind.SendBatch or WorkerCommandKind.ReceiveBatch)
                    header.Add("TradeRecovery", $"trade={run.TradeOperationId}; command={pending.Command.Id}; peer={pending.PeerId}; side={pending.Command.Kind}; responsePresent={pending.Response != null}; ambiguous={pending.Response?.Ambiguous}; autoReconciled={pending.Response?.AutoReconciled}; operatorReviewed={pending.Response?.OperatorReviewed}; beforeQuantity={pending.Response?.BeforeQuantity}; currentQuantity={pending.Response?.CurrentQuantity}; expectedQuantity={pending.Command.Operation.Quantity}; neverStarted={pending.Response?.NeverStarted}; unchanged={pending.Response?.Unchanged}");
            }
        }
        if (activeWorker is { } worker)
            header.Add("Worker", $"command={worker.Command.Id}; job={worker.Command.JobId}; kind={worker.Command.Kind}/{worker.Command.Operation.Kind}; character={worker.Command.Operation.CharacterId}; item={worker.Command.Operation.ItemId}; HQ={worker.Command.Operation.HighQuality}; quantity={worker.Command.Operation.Quantity}; tradeStarted={worker.TradeStarted}");
        foreach (var record in workerRecords.Values.Where(record => record.StorageCheckpoint != null
                     && (record.Response == null || record.Response.Ambiguous)).Take(3))
        {
            var checkpoint = record.StorageCheckpoint!;
            header.Add("StorageCheckpoint", $"command={record.Command.Id}; character={checkpoint.CharacterId}; item={checkpoint.ItemId}; HQ={checkpoint.HighQuality}; kind={checkpoint.Kind}; retainer={checkpoint.RetainerId}; bagBefore={checkpoint.BagBeforeQuantity}; retainerBefore={checkpoint.RetainerBeforeQuantity}; attempted={checkpoint.AttemptedQuantity}; confirmedBefore={checkpoint.ConfirmedMovedBefore}; recordedAt={checkpoint.RecordedAt:O}");
        }
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "AsheTrader", "AutoRetainer", "Lifestream", "vnavmesh", "InventoryTools", "AllaganTools" };
            foreach (var installed in Plugin.PluginInterface.InstalledPlugins.Where(x => names.Contains(x.InternalName)))
                header.Add("Plugin", $"{installed.InternalName} {installed.Version}; loaded={installed.IsLoaded}");
            var ar = plugin.AutoRetainer.GetStatus();
            var ls = plugin.Lifestream.GetStatus();
            header.Add("Integration", $"AutoRetainer ready={ar.Ready}, busy={ar.Busy}, multi={ar.MultiModeEnabled}; Lifestream ready={ls.Ready}, busy={ls.Busy}");
        }
        catch (Exception ex) { header.Add("Integration", $"Could not read plugin status: {ex.GetType().Name}"); }
        var report = new StringBuilder();
        report.AppendLine("Ashe's Trader diagnostics — includes character/retainer identifiers and menu labels; excludes pairing keys, configuration dumps and chat.");
        report.AppendLine(header.ExportRecent(10000));
        report.AppendLine("--- Latest trace (28,000-character budget, retained entries oldest first) ---");
        report.AppendLine(diagnosticTrace.ExportRecent(28000));
        return report.ToString();
    }
}
