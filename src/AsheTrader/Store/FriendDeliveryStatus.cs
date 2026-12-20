using AsheTrader.Core.Ui;
using AsheTrader.Workflow;

namespace AsheTrader.Store;

/// <summary>One presentation for the store banner and the activity timeline.</summary>
internal static class FriendDeliveryStatus
{
    public static FriendDeliveryPresentation Read(FriendTransferService service, WorkflowService workflow)
    {
        var active = service.Active;
        var run = service.Supplying && active != null && workflow.Run?.FriendRequestId == active.Id ? workflow.Run : null;
        var finalizing = service.FinalizingDelivery || run?.Step == CoordinatorStep.Finished;
        return FriendDeliveryPresentation.Create(new()
        {
            Finalizing = finalizing,
            EndedByUser = service.FinalizingDelivery || run?.EndedByUser == true,
            WaitingForStop = finalizing && (workflow.WaitingForEndStop || active?.Control?.HostStoppedAt == null || active?.Control?.GuestStoppedAt == null),
            HostedSessionConnected = workflow.FriendDeliveryTransportReady,
            MatchingRunPaused = run is { Step: not CoordinatorStep.Finished, Paused: true },
            UserPaused = service.PausedByUser,
            NeedsReconnect = service.NeedsReconnect && (!finalizing || service.FinalizingDelivery),
            AutomaticRecoveryEnabled = service.AutomaticRecoveryEnabled,
            Queued = active?.State == "queued",
            Attention = service.RecoveryAttention,
            WaitReason = service.DeliveryWaitReason,
            Status = service.Supplying && workflow.FriendDeliveryConnected ? workflow.Status : service.Status,
        });
    }
}
