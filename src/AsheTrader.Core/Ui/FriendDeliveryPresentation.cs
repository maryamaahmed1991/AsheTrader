namespace AsheTrader.Core.Ui;

/// <summary>Display facts for one request; never grants permission to execute it.</summary>
public readonly record struct FriendDeliveryDisplayState
{
    public bool Finalizing { get; init; }
    public bool EndedByUser { get; init; }
    public bool WaitingForStop { get; init; }
    public bool HostedSessionConnected { get; init; }
    public bool MatchingRunPaused { get; init; }
    public bool UserPaused { get; init; }
    public bool NeedsReconnect { get; init; }
    public bool AutomaticRecoveryEnabled { get; init; }
    public bool Queued { get; init; }
    public string Attention { get; init; }
    public string WaitReason { get; init; }
    public string Status { get; init; }
}

public readonly record struct FriendDeliveryPresentation(ActivityState State, string Label, string Detail, bool Finalizing)
{
    public static string OrderLabel(string state, string? receiptOutcome) => state switch
    {
        "queued" => "Reserved · waiting", "active" => "Delivering",
        "completed" when receiptOutcome == "Ended" => "Ended",
        "completed" => "Delivered", "cancelled" => "Cancelled", _ => state,
    };

    public static FriendDeliveryPresentation Create(FriendDeliveryDisplayState state)
    {
        // An ended job must never look resumable, even if its old server order is
        // still active or a different paired connection happens to be online.
        if (state.Finalizing)
        {
            if (!string.IsNullOrEmpty(state.Attention))
                return new(ActivityState.Attention, "NEEDS ATTENTION", state.Attention, true);
            if (state.NeedsReconnect)
                return new(ActivityState.Attention, "NEEDS ATTENTION", "Finalization is stopped. Retry to close this delivery; remaining transfers will not restart.", true);
            if (state.WaitingForStop)
                return new(ActivityState.Waiting, "ENDING DELIVERY",
                    (!string.IsNullOrEmpty(state.WaitReason) ? state.WaitReason + " " : "Delivery ended. Waiting for the other client to confirm its actions have stopped. ")
                        + "Remaining transfers will not restart.", true);
            if (!string.IsNullOrEmpty(state.WaitReason))
                return new(ActivityState.Waiting, "FINALIZING", state.WaitReason, true);
            return new(ActivityState.Waiting, "FINALIZING",
                state.EndedByUser ? "Delivery ended. Publishing its final receipt and settling the reservation."
                    : "Transfers finished. Completing the delivery and publishing its receipt.", true);
        }
        if (!string.IsNullOrEmpty(state.Attention))
            return new(ActivityState.Attention, "NEEDS ATTENTION", state.Attention, false);
        if (state.UserPaused)
            return new(ActivityState.Paused, "PAUSED", "Delivery paused on this client. Continue it when ready; reserved stock is retained.", false);
        if (state.NeedsReconnect)
            return new(ActivityState.Attention, "NEEDS ATTENTION", "Delivery is stopped on this client. Retry when the reported issue is resolved.", false);
        if (state.Queued)
            return new(ActivityState.Waiting, "QUEUED", "Stock reserved. Waiting for the supplier and receiving client to be ready.", false);
        if (!string.IsNullOrEmpty(state.WaitReason))
            return new(ActivityState.Waiting, "WAITING", state.WaitReason, false);
        if (!state.HostedSessionConnected)
            return new(ActivityState.Waiting, "CONNECTING", "Waiting for this request's supplier and receiving client to connect.", false);
        if (state.MatchingRunPaused && state.AutomaticRecoveryEnabled)
            return new(ActivityState.Recovering, "RECOVERING", "Waiting for both clients to be ready, then checking saved progress and continuing automatically.", false);
        if (state.MatchingRunPaused)
            return new(ActivityState.Paused, "PAUSED", "Delivery is paused. Continue it on the client that paused the request.", false);
        return new(ActivityState.Working, "DELIVERING", state.Status ?? "", false);
    }
}
