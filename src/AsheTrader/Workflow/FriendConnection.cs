using AsheTrader.Core.Store;
using AsheTrader.Core.Networking;
using Newtonsoft.Json;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    private FriendOrder? friendOrder;
    private SavedTransferJob? friendTemplate;
    private bool friendPreviousHost;
    private bool friendPreviousSuppressed;
    private bool friendCompletionChecked;
    private bool remoteFriendRecoveryReady;
    private bool friendNeedsRecoveryPreparation;
    private long friendResumeAt;
    private int friendResumeAttempts;
    private long? friendIdleSince;
    public bool FriendDeliveryConnected => friendOrder!=null;
    public bool FriendDeliveryTransportReady => friendOrder!=null && HasAcceptedConnection;
    private bool RemoteControlAllowed => friendOrder!=null || Settings.AllowRemoteControl;
    public bool CanStartFriendDelivery => LocalReadyForJob && Run is not {Step:not CoordinatorStep.Finished}
        && !WaitingForPeer && !HasQueuedTransfer && !completionDeadline.HasValue && !plugin.CompletionHandoff.Pending
        && !workerRecords.Values.Any(r=>!cancelledCommands.Contains(r.Command.Id)&&r.Command.Kind is WorkerCommandKind.SendBatch or WorkerCommandKind.ReceiveBatch && (r.Response==null||r.Response.Ambiguous))
        && (!Connected || RemoteReadyForJob && !remoteHasUnfinishedJob);
    public bool FriendDeliveryFinished => friendOrder!=null && host && Run is {Step:CoordinatorStep.Finished}
        && Run.ScheduleOccurrenceId==friendOrder.Id && (!Run.CompletedNormally||friendCompletionChecked)
        && !WaitingForEndStop && !completionDeadline.HasValue && FriendWorkerIdle;
    public bool FriendWorkerIdle => activeWorker==null && !executor.IsBusy && !plugin.Trader.IsRunning && !plugin.CompletionHandoff.Pending;
    public bool CanRestoreFriendDelivery(FriendOrder order) => LocalReadyForJob && !WaitingForPeer && !HasQueuedTransfer
        && !completionDeadline.HasValue && !plugin.CompletionHandoff.Pending
        && (Run is not {Step:not CoordinatorStep.Finished} || Run.FriendRequestId==order.Id && Run.Paused)
        && !workerRecords.Values.Any(r=>!cancelledCommands.Contains(r.Command.Id)&&r.Command.JobId!=order.Id && r.Command.Kind is WorkerCommandKind.SendBatch or WorkerCommandKind.ReceiveBatch && (r.Response==null||r.Response.Ambiguous));

    private static EndedFriendRunIdentity EndedFriendIdentity(CoordinatorRun run) => new(run.RunId,
        run.Job.Definition.Id, run.FriendRequestId, run.ScheduleOccurrenceId,
        run.Step == CoordinatorStep.Finished, run.EndedByUser, run.CompletedNormally);

    public bool IsEndedFriendDelivery(FriendOrder order) => Run is { } run
        && FriendDeliveryCleanupPolicy.IsEndedSupplierRun(order, Settings.PeerId, EndedFriendIdentity(run));

    private bool EndingFriendDelivery => friendOrder is { } order && IsEndedFriendDelivery(order);

    public bool CanRestoreEndedFriendDelivery(FriendOrder order)
    {
        if (Run is not { } run || !IsEndedFriendDelivery(order)) return false;
        // Reattaching this ended request only sends its durable stop and receipt.
        // Keep every ordinary-work guard, except this run's own stop acknowledgment.
        var idle = !Busy && !plugin.Trader.IsRunning && !plugin.Fuel.Active
            && !plugin.FuelQueue.HasUnfinishedRun && !plugin.Utilities.HasUnfinishedRun
            && plugin.Listings?.Busy != true && journalHealthy && !WaitingForPeer && !HasQueuedTransfer
            && !completionDeadline.HasValue && !plugin.CompletionHandoff.Pending
            && (friendOrder == null || friendOrder.Id == order.Id)
            && !workerRecords.Values.Any(r => !cancelledCommands.Contains(r.Command.Id)
                && r.Command.JobId != order.Id && r.Command.Kind is WorkerCommandKind.SendBatch or WorkerCommandKind.ReceiveBatch
                && (r.Response == null || r.Response.Ambiguous));
        var matchingArchive = TryGetEndedFriendStop(order, out _);
        var unrelatedStop = endedJobs.Values.Any(e => e.Record.Outgoing && !e.Record.Acknowledged
            && e.Record.Request.RunId != run.RunId);
        return FriendDeliveryCleanupPolicy.CanRestoreTransport(order, Settings.PeerId,
            EndedFriendIdentity(run), idle, matchingArchive, unrelatedStop);
    }

    private bool FriendRecoveryReady => friendOrder!=null && !EndingFriendDelivery && plugin.Friends.AutomaticRecoveryEnabled
        && journalHealthy && !friendNeedsRecoveryPreparation && FriendWorkerIdle;

    private void UpdateFriendRecoveryPreparation(long now)
    {
        if(friendOrder==null||EndingFriendDelivery||!friendNeedsRecoveryPreparation||!plugin.Friends.AutomaticRecoveryEnabled||!journalHealthy||!FriendWorkerIdle)return;
        if(!Plugin.ClientState.IsLoggedIn||Plugin.ObjectTable.LocalPlayer==null) {friendIdleSince=null;return;}
        if(!plugin.AutoRetainer.TryDisableMultiMode(out var reason))
        {friendIdleSince=null;return;} // Plugin readiness may be transient during reload.
        if(plugin.AutoRetainer.GetStatus().Busy!=false||plugin.Lifestream.GetStatus().Busy!=false) {friendIdleSince=null;return;}
        friendIdleSince??=now;
        if(now-friendIdleSince.Value<500)return;
        friendNeedsRecoveryPreparation=false;
    }

    private void ScheduleFriendRecovery()
    {
        if(friendOrder==null)return;
        friendNeedsRecoveryPreparation=true;friendIdleSince=null;
        friendResumeAt=Math.Max(friendResumeAt,Environment.TickCount64+FriendRecoveryState.RetryDelay(friendResumeAttempts+1));
    }
    partial void OnExplicitEndRequested() {if(friendOrder!=null || Run?.FriendRequestId==plugin.Friends.Active?.Id && Run?.FriendRequestId!=null)plugin.Friends.RecordDeliveryEnd();}
    partial void BlockAutomaticFriendRecovery(string reason) {if(friendOrder!=null)plugin.Friends.HoldRecovery(reason);}
    public void ConnectFriendDelivery(StoreAccess access,FriendOrder order,SavedTransferJob? template)
    {
        if(friendOrder!=null) {if(friendOrder.Id==order.Id)return;throw new InvalidOperationException("Finish the active friend delivery first.");}
        var supplying=access.Role=="publisher";
        if(order.State!="active" || (supplying?order.HostPeer:order.GuestPeer)!=Settings.PeerId)throw new InvalidDataException("This request belongs to another PC.");
        var ending = IsEndedFriendDelivery(order);
        if(ending ? !CanRestoreEndedFriendDelivery(order) : !CanStartFriendDelivery && !CanRestoreFriendDelivery(order))
            throw new InvalidOperationException("Finish the current job before connecting the friend delivery.");
        if(ending) PrepareEndedFriendStop(order);
        friendPreviousHost=host;friendPreviousSuppressed=autoConnectionSuppressed;
        friendOrder=order;friendTemplate=template;host=supplying;friendCompletionChecked=false;
        remoteFriendRecoveryReady=false;friendResumeAttempts=0;friendResumeAt=Environment.TickCount64+5000;
        friendNeedsRecoveryPreparation=!ending;friendIdleSince=null;
        scanner.Stop();advertiser.Stop();peer.Stop();autoConnectionSuppressed=true;
        localDirectory.Withdraw();
        CancelItemSearch();inventorySender=null;inventoryReceiver=null;
        selectedCoordinatorId=null;connectionId=null;acceptedPeerId=null;RemoteRoster=null;wasConnected=false;remoteReady=false;remoteHasUnfinishedJob=false;
        peer.StartHosted(access,order,supplying);error="";
    }
    public void StartFriendDelivery()
    {
        // Ending reconnects the transport solely to stop the peer and publish the
        // existing receipt. It never relogs, changes AR mode, or resumes the run.
        if(EndingFriendDelivery)return;
        if (friendOrder != null && host && HasAcceptedConnection && RemoteRoster is { ProtocolVersion: < 9 })
        { plugin.Friends.HoldRecovery("Update both clients to use saved store-delivery progress and cancellation."); return; }
        if(friendOrder==null||!host||!HasAcceptedConnection||RemoteRoster is not {ProtocolVersion:>=6}||!RemoteReadyForJob)return;
        if(Run?.ScheduleOccurrenceId==friendOrder.Id)
        {
            if (Run.Step != CoordinatorStep.Finished && !plugin.Friends.CloudCanAdvance(friendOrder, Run.RunId)) return;
            if(FriendRecoveryState.CanResumeJournal(plugin.Friends.AutomaticRecoveryEnabled,remoteFriendRecoveryReady,
                Run.FriendRequestId==friendOrder.Id,Run.Paused,Run.Step==CoordinatorStep.Finished,journalHealthy,
                FriendRecoveryReady,RemoteReadyForJob) && Environment.TickCount64>=friendResumeAt)
            {
                friendResumeAt=Environment.TickCount64+FriendRecoveryState.RetryDelay(++friendResumeAttempts);
                RecordDiagnostic($"Automatically resuming friend request {friendOrder.Id}; attempt={friendResumeAttempts}; saved step={Run.Step}");
                try {Resume();}
                catch(InvalidDataException ex) {plugin.Friends.HoldRecovery(ex.Message);}
                catch(Exception ex) {Run.Status="Waiting to reconcile automatically: "+ex.Message;RecordDiagnostic(Run.Status);}
                return;
            }
            // Reattach the existing journal; a terminal receipt must not hide a lost AR handoff.
            if(Run.Step==CoordinatorStep.Finished&&!friendCompletionChecked)
            {
                friendCompletionChecked=true;
                if(Run.CompletedNormally)
                {
                    if(Run.CompletionCommands.Count==0)BeginCompletionHandoff();
                    else if(!completionDeadline.HasValue&&Run.CompletionCommands.Any(c=>c.Response==null))
                    {completionDeadline=Environment.TickCount64+60000;nextCompletionSend=0;}
                }
            }
            return;
        }
        if(!FriendRecoveryReady||!remoteFriendRecoveryReady)return;
        var job=FriendTransferPolicy.Build(friendOrder,friendTemplate??throw new InvalidOperationException("Friend profile unavailable."),plugin.Config.Characters.Select(c=>c.ContentId));
        Start(job,false,friendOrder.Id,"Friend request",friendOrder.Id);
    }
    public void ReleaseFriendDelivery()
    {
        if(friendOrder==null)return;
        if(!FriendWorkerIdle||host&&Run is {Step:not CoordinatorStep.Finished})throw new InvalidOperationException("End and reconcile the delivery before disconnecting.");
        peer.Stop();friendOrder=null;friendTemplate=null;host=friendPreviousHost;autoConnectionSuppressed=friendPreviousSuppressed;
        remoteFriendRecoveryReady=false;friendNeedsRecoveryPreparation=false;
        trustedRun.Cancel();
        connectionId=null;acceptedPeerId=null;selectedCoordinatorId=null;wasConnected=false;RemoteRoster=savedRemoteRoster;remoteReady=false;
        nextConnectAt=nextDevicePoll=0;error="";
    }
    public void ReconnectFriendDelivery(StoreAccess access,FriendOrder order)
    {
        if(friendOrder==null||Connected)return;
        if(!FriendWorkerIdle)throw new InvalidOperationException("Wait for local delivery actions to stop before reconnecting.");
        peer.StartHosted(access,order,host);connectionId=null;acceptedPeerId=null;wasConnected=false;RemoteRoster=null;remoteReady=false;
    }
    private bool FriendCharacterAllowed(ulong id) => friendOrder==null || (host
        ? friendTemplate?.ItemDefinitions.Any(d=>d.Sources.Contains(id))==true
        : id.ToString(System.Globalization.CultureInfo.InvariantCulture)==friendOrder.Recipient.ContentId);
    partial void ValidateStartContext(Guid? friendRequest)
    {
        if (WaitingForEndStop) throw new InvalidOperationException("The previous job has ended. Waiting for the other client to acknowledge stopping; no reconciliation is needed. Update both clients if this persists.");
        if(friendOrder!=null&&friendRequest!=friendOrder.Id)throw new InvalidOperationException("Finish the friend delivery before starting another transfer.");
    }
    partial void ValidateResumeContext()
    {
        if(Run?.FriendRequestId is {} request&&friendOrder?.Id!=request)
            throw new InvalidOperationException("Reconnect this request in Stores → Friend deliveries before resuming it.");
        if (friendOrder is { } order && Run is { } run && !plugin.Friends.CloudCanAdvance(order, run.RunId))
            throw new InvalidOperationException("Waiting for the saved delivery status. An ended delivery cannot resume.");
    }
    private void ValidateFriendMessage(PeerMessage message)
    {
        if(friendOrder==null)return;
        string[] allowed=host?["heartbeat","device-ready","roster","roster-request","response","trade-tally-result","trade-settle-result","job-ended","pause"]
            :["heartbeat","device-ready","roster","roster-request","command","query","trade-tally","trade-settle","end-job","pause"];
        if(!allowed.Contains(message.Kind))throw new InvalidDataException("Message is outside the friend delivery.");
        if(!host&&message.Kind is "query" or "trade-tally" or "trade-settle")
        {
            var id=message.Kind=="query"?Decode<Guid>(message.Payload):message.Kind=="trade-tally"?Decode<TradeTallyRequest>(message.Payload).CommandId:Decode<AutomaticTradeResolution>(message.Payload).CommandId;
            if(workerRecords.TryGetValue(id,out var record)&&record.Command.JobId!=friendOrder.Id)throw new InvalidDataException("Cannot inspect another job through a friend connection.");
        }
    }
}
