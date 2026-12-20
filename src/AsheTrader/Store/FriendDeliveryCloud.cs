using AsheTrader.Core.Jobs;
using AsheTrader.Core.Store;
using AsheTrader.Workflow;
using Newtonsoft.Json;

namespace AsheTrader.Store;

internal sealed partial class FriendTransferService
{
    private Task<Action>? cloudOperation;
    private FriendDeliveryControl? cloudControl;
    private Guid cloudOrder;
    private long cloudCheckedAt, nextCloudPoll, nextCheckpoint;
    private long checkpointJournalRevision = -1;
    private int cloudFailures;
    public string CloudStatus { get; private set; } = "";
    public string CloudDiagnostics => $"order={cloudOrder}; checkedAgeMs={(cloudCheckedAt == 0 ? -1 : Environment.TickCount64 - cloudCheckedAt)}; "
        + $"pendingRequest={cloudOperation != null}; run={cloudControl?.RunId}; savedSequence={cloudControl?.Progress?.Sequence}; "
        + $"pendingSequence={settings.Cloud?.PendingProgress?.Sequence}; localStop={settings.Cloud?.StopRequested}; "
        + $"stopAt={cloudControl?.StopRequestedAt}; hostStopped={cloudControl?.HostStoppedAt}; guestStopped={cloudControl?.GuestStoppedAt}; status={CloudStatus}";

    private bool CloudClosing(FriendOrder order) => settings.Cloud is { StopRequested: true } state && state.OrderId == order.Id
        || cloudControl?.OrderId == order.Id && cloudControl.StopRequestedAt.HasValue;
    private bool CloudReady(FriendOrder order) => healthy && cloudCheckedAt != 0 && cloudOrder == order.Id && cloudControl?.OrderId == order.Id
        && Environment.TickCount64 - cloudCheckedAt < 30_000 && !CloudClosing(order)
        && cloudControl.State is "queued" or "active";
    public bool CloudCanAdvance(FriendOrder order, Guid runId) => CloudReady(order) && cloudControl?.RunId == runId;

    public bool CanStopDelivery(FriendOrder order) => healthy && settings.Active?.Id == order.Id
        && order.State == "active" && !CloudClosing(order)
        && (settings.Supplying ? order.HostPeer : order.GuestPeer) == plugin.Config.Workflow.PeerId;

    public void StopDelivery(FriendOrder order)
    {
        if (!CanStopDelivery(order)) throw new InvalidOperationException("This client has no active delivery to end.");
        try { RecordDeliveryEnd(); }
        finally { plugin.Workflow.StopCloudDeliveryLocally(order); }
    }

    // Called before the workflow writes its ended journal, and before any cloud request.
    public void RecordDeliveryEnd()
    {
        if (settings.Active is not { } order) return;
        EnsureCloudOrder(order);
        settings.Cloud!.StopRequested = true;
        stopGeneration++; armed = false; settings.Enabled = false; settings.Recovery.Pause();
        Save();
        nextCloudPoll = nextCheckpoint = 0;
        SetDeliveryWait("Delivery ended here. Saving the stop request; the other client can acknowledge it when online.");
    }

    private void EnsureCloudOrder(FriendOrder order)
    {
        if (settings.Cloud?.OrderId != order.Id)
        { settings.Cloud = new() { OrderId = order.Id }; Save(); }
        if (cloudOrder == order.Id) return;
        cloudOrder = order.Id; cloudControl = null; cloudCheckedAt = 0;
        nextCloudPoll = nextCheckpoint = 0; checkpointJournalRevision = -1; cloudFailures = 0;
    }

    private Guid? LocalDeliveryRun(FriendOrder order) => plugin.Workflow.Run?.FriendRequestId == order.Id
        ? plugin.Workflow.Run.RunId : null;

    private void ObserveCloud(FriendOrder expected, FriendDeliveryControl control)
    {
        if (settings.Active?.Id != expected.Id) return;
        FriendDeliveryCloudState.Validate(expected, control, plugin.Config.Workflow.PeerId, LocalDeliveryRun(expected));
        if (control.StopRequestedAt.HasValue)
        {
            if (!settings.Cloud!.StopRequested) { settings.Cloud.StopRequested = true; Save(); }
            // Cancellation must stop matching local actions even if a later progress
            // comparison finds missing evidence and prevents final settlement.
            plugin.Workflow.StopCloudDeliveryLocally(expected);
        }
        if (settings.Supplying && control.State == "active" && control.RunId.HasValue)
        {
            if (plugin.Workflow.Run is not { } local || local.FriendRequestId != expected.Id || local.RunId != control.RunId)
                throw new InvalidDataException("The store has a started delivery without its matching local journal. It cannot be restarted as a new job.");
            if (control.Progress is { } progress)
            {
                var saved = JsonConvert.DeserializeObject<TradeReceipt>(progress.Receipt,
                    new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None, MaxDepth = 32 })
                    ?? throw new InvalidDataException("The delivery checkpoint is invalid.");
                var current = TradeHistoryProjection.Create(local);
                if (saved.Id != local.RunId || saved.Items == null || saved.Items.Any(i =>
                    (current.Items.SingleOrDefault(v => v.ItemId == i.ItemId && v.HighQuality == i.HighQuality)?.Delivered ?? 0) < i.Delivered))
                    throw new InvalidDataException("The cloud has confirmed deliveries missing from the local journal. Preserve diagnostics; replay is blocked.");
            }
        }
        var priorPending = settings.Cloud!.PendingProgress;
        var changed = settings.Active.State != control.State
            || JsonConvert.SerializeObject(settings.Active.Control) != JsonConvert.SerializeObject(control);
        settings.Cloud.Observe(expected, control, plugin.Config.Workflow.PeerId, LocalDeliveryRun(expected));
        cloudControl = control; cloudCheckedAt = Environment.TickCount64;
        settings.Active = settings.Active with { State = control.State, Control = control };
        if (changed || priorPending != settings.Cloud.PendingProgress) Save();
        cloudFailures = 0; CloudStatus = "Delivery progress is saved to the store.";
        if (control.StopRequestedAt.HasValue)
        {
            armed = false;
            nextCheckpoint = 0;
            plugin.Workflow.ApplyCloudDeliveryStop(expected, control);
            SetDeliveryWait(control.HostStoppedAt.HasValue && control.GuestStoppedAt.HasValue
                ? "Both clients stopped. Saving confirmed deliveries and closing the order…"
                : "Stop saved. Waiting for " + (!control.HostStoppedAt.HasValue && !control.GuestStoppedAt.HasValue
                    ? "both clients to confirm their actions stopped." : !control.HostStoppedAt.HasValue
                        ? "the supplier to confirm its actions stopped." : "the recipient to confirm its actions stopped."));
        }
    }

    private void BeginCloud(Func<Task<Action>> operation)
    {
        cloudOperation = operation();
        nextCloudPoll = Environment.TickCount64 + 3000;
    }

    private void UpdateCloudDelivery()
    {
        if (cloudOperation is { IsCompleted: true } finished)
        {
            cloudOperation = null;
            try { finished.GetAwaiter().GetResult()(); }
            catch (Exception ex)
            {
                cloudCheckedAt = 0; // Never replay work using a rejected or stale control snapshot.
                nextCloudPoll = Environment.TickCount64 + FriendRecoveryState.RetryDelay(++cloudFailures);
                CloudStatus = FriendRecoveryState.IsTransientServiceFailure(ex)
                    ? "Store connection interrupted; saved progress and stop requests will retry automatically."
                    : "Delivery cloud sync needs attention: " + ex.Message;
                if (settings.Active is { } active && (!CloudReady(active) || CloudClosing(active))) SetDeliveryWait(CloudStatus);
                // Do not discard the outbox or an ended journal after a failed upload.
            }
        }
        if (!healthy || settings.Active is not { } order) return;
        EnsureCloudOrder(order);
        if (plugin.Workflow.IsEndedFriendDelivery(order) && !settings.Cloud!.StopRequested)
        { settings.Cloud!.StopRequested = true; Save(); nextCloudPoll = 0; }
        if (settings.Cloud!.StopRequested) plugin.Workflow.StopCloudDeliveryLocally(order);
        if (cloudOperation != null || Environment.TickCount64 < nextCloudPoll) return;
        StoreAccess access;
        try { access = Access(); }
        catch (Exception ex) { CloudStatus = ex.Message; nextCloudPoll = Environment.TickCount64 + 15000; return; }

        var control = cloudControl;
        if (control == null || Environment.TickCount64 - cloudCheckedAt >= 3000)
        {
            BeginCloud(async () =>
            {
                var latest = await api.Control(access, order.Id, lifetime.Token);
                FriendOrder? terminal = null;
                if (latest.State is "completed" or "cancelled")
                    terminal = await api.Order(access, order.Id, lifetime.Token);
                return () =>
                {
                    ObserveCloud(order, latest);
                    if (terminal != null) CompleteCloudOrder(terminal);
                    // Process a just-observed stop or unsent checkpoint without a poll delay.
                    nextCloudPoll = 0;
                };
            });
            return;
        }
        if (control.State is "completed" or "cancelled")
        {
            // A terminal order cannot be resumed, including when the receipt is still loading.
            nextCloudPoll = Environment.TickCount64 + 3000;
            return;
        }
        if (settings.Cloud.StopRequested)
        {
            var stop = settings.Supplying ? plugin.Workflow.CloudDeliveryStop(order) : null;
            var notStarted = settings.Supplying && LocalDeliveryRun(order) == null && control.RunId == null
                && settings.Recovery.PendingClaimId == order.Id && plugin.Workflow.CanConfirmFriendDeliveryNotStarted(order);
            if (!control.StopRequestedAt.HasValue || settings.Supplying && control.Stop == null)
            {
                if (settings.Supplying && control.RunId.HasValue && stop == null)
                { SetDeliveryWait("This delivery has a cloud run but no matching local journal. Preserve diagnostics; it will not restart."); nextCloudPoll = Environment.TickCount64 + 15000; return; }
                if (settings.Supplying && control.StopRequestedAt.HasValue && stop == null && !notStarted)
                { SetDeliveryWait("Stop saved. The supplier cannot prove this delivery never started; its original journal is required to close it."); nextCloudPoll = Environment.TickCount64 + 15000; return; }
                BeginCloud(async () =>
                {
                    var updated = await api.Stop(access, order.Id, stop, lifetime.Token, notStarted);
                    return () => { ObserveCloud(order, updated); nextCloudPoll = 0; };
                });
                return;
            }
        }

        if (settings.Supplying && LocalDeliveryRun(order).HasValue)
        {
            PrepareCloudCheckpoint(order, control);
            if (settings.Cloud.PendingProgress is { } checkpoint)
            {
                BeginCloud(async () =>
                {
                    var updated = await api.Progress(access, order.Id, checkpoint, lifetime.Token);
                    return () => { ObserveCloud(order, updated); nextCloudPoll = 0; };
                });
                return;
            }
        }
        if (control.Stop is { } manifest && plugin.Workflow.CloudDeliveryLocallyStopped(order, control)
            && (settings.Supplying ? !control.HostStoppedAt.HasValue : !control.GuestStoppedAt.HasValue))
        {
            BeginCloud(async () =>
            {
                var updated = await api.Stopped(access, order.Id, manifest.RunId, manifest.JobId, lifetime.Token);
                return () => { ObserveCloud(order, updated); nextCloudPoll = 0; };
            });
            return;
        }
        if (settings.Supplying && control.Stop != null && control.HostStoppedAt.HasValue && control.GuestStoppedAt.HasValue
            && plugin.Workflow.CloudDeliveryLocallyStopped(order, control) && settings.Cloud.PendingProgress == null)
        {
            var receipt = CloudReceipt(plugin.Workflow.Run!);
            BeginCloud(async () =>
            {
                await api.Finish(access, order.Id, JsonConvert.SerializeObject(receipt), lifetime.Token);
                return () => CompleteCloudOrder(order with { State = "completed", Receipt = JsonConvert.SerializeObject(receipt), Control = control });
            });
            return;
        }
        nextCloudPoll = Environment.TickCount64 + 1000;
    }

    private void PrepareCloudCheckpoint(FriendOrder order, FriendDeliveryControl control)
    {
        if (settings.Cloud!.PendingProgress != null || plugin.Workflow.Run is not { } run || run.FriendRequestId != order.Id) return;
        var revision = plugin.Workflow.DeliveryJournalRevision;
        if (control.RunId.HasValue && (revision == checkpointJournalRevision || Environment.TickCount64 < nextCheckpoint)) return;
        if (control.RunId.HasValue && control.RunId != run.RunId) throw new InvalidDataException("Cloud run differs from local delivery.");
        var receipt = CloudReceipt(run);
        var uncertain = run.Pending.Any(p => p.Response?.Ambiguous == true)
            || run.VisitItems.Values.Select(v => v.Journal).Concat(run.CompletedItems.Select(i => i.Journal)).Append(run.Journal)
                .Where(j => j != null).Any(j => j!.Operations.Any(op => op.State == TransferOperationState.NeedsReconciliation
                    || run.EndedByUser && op.State is TransferOperationState.Issued or TransferOperationState.Observed));
        var kind = run.NeedsAttention ? "attention" : run.TradeRecovery != null ? "recovering" : run.Paused ? "waiting" : "working";
        var detail = run.NeedsAttention ? "An operation could not be verified. Confirmed quantities are retained; local diagnostics have the details."
            : run.TradeRecovery != null ? "Checking inventory evidence after an interrupted trade. No uncertain movement is counted as delivered."
            : run.Paused ? "Delivery paused. Confirmed progress is retained."
            : "Delivery step: " + run.Step + ".";
        var sequence = checked(Math.Max(settings.Cloud.Sequence, control.Progress?.Sequence ?? 0) + 1);
        settings.Cloud.Sequence = sequence;
        settings.Cloud.PendingProgress = new(run.RunId, order.Id, sequence, JsonConvert.SerializeObject(receipt), uncertain, new(kind, detail));
        Save();
        checkpointJournalRevision = revision;
        nextCheckpoint = Environment.TickCount64 + 5000;
    }

    private static TradeReceipt CloudReceipt(CoordinatorRun run)
    {
        var receipt = TradeHistoryProjection.Create(run);
        receipt.Movements = []; receipt.Characters = []; receipt.Notes = receipt.Notes.TakeLast(10).ToList();
        if (run.Step != CoordinatorStep.Finished) receipt.Outcome = run.Paused ? "Paused" : "In progress";
        return receipt;
    }

    private void CompleteCloudOrder(FriendOrder terminal)
    {
        if (settings.Active?.Id != terminal.Id || !plugin.Workflow.FriendWorkerIdle) return;
        if (terminal.State == "completed")
        {
            var receipt = JsonConvert.DeserializeObject<TradeReceipt>(terminal.Receipt ?? "null",
                new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None, MaxDepth = 32 })
                ?? throw new InvalidDataException("The completed delivery has no receipt.");
            if (receipt.Id == Guid.Empty || cloudControl?.RunId is { } runId && receipt.Id != runId
                || receipt.Items == null || receipt.Items.Count > 50 || receipt.Items.Any(i =>
                    !terminal.Items.Any(item => item.ItemId == i.ItemId && item.HighQuality == i.HighQuality && i.Delivered <= item.Quantity)))
                throw new InvalidDataException("Invalid final delivery receipt.");
            plugin.Workflow.TradeHistory.Record(receipt);
            if (!plugin.Workflow.TradeHistory.Records.Any(r => r.Id == receipt.Id)) throw new IOException("Could not save the delivery receipt.");
        }
        else if (terminal.State != "cancelled") return;
        plugin.Workflow.ReleaseFriendDelivery();
        settings.Active = null; Save(); DeliveryWaitReason = "";
        Status = terminal.State == "cancelled" ? "Request ended before delivery began." : "Delivery closed. Confirmed partial quantities are saved for invoicing.";
        nextStockRefresh = Environment.TickCount64 + 60000;
        IncomingOrders = IncomingOrders.Select(o => o.Id == terminal.Id ? terminal : o).ToArray();
        RequestedOrders = RequestedOrders.Select(o => o.Id == terminal.Id ? terminal : o).ToArray();
    }
}
