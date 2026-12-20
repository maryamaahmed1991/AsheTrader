namespace AsheTrader.Core.Store;

/// <summary>Durable operator intent, separate from temporary workflow pauses.</summary>
public sealed class FriendRecoveryState
{
    public bool UserPaused { get; set; }
    public string AttentionReason { get; set; } = "";
    // Ending a delivery still needs its stop acknowledgment and hosted receipt.
    // A gameplay pause must not prevent that cleanup, but cleanup failures can.
    public string FinalizationAttentionReason { get; set; } = "";
    // Saved before claiming server stock, cleared once the transfer journal exists.
    public Guid? PendingClaimId { get; set; }
    public bool CanRestoreClaim(Guid requestId, Guid? journalRequestId) =>
        journalRequestId == requestId || PendingClaimId == requestId;
    public bool CanRun => !UserPaused && string.IsNullOrEmpty(AttentionReason);
    public bool CanFinalize => string.IsNullOrEmpty(FinalizationAttentionReason);
    public void Resume() { UserPaused = false; AttentionReason = FinalizationAttentionReason = ""; }
    public void Pause() => UserPaused = true;
    public void Block(string reason) => AttentionReason = reason;
    public void BlockFinalization(string reason) => FinalizationAttentionReason = reason;

    public static int RetryDelay(int failures) => Math.Min(60_000, 5_000 * (1 << Math.Clamp(failures - 1, 0, 4)));

    public static bool IsTransientServiceFailure(Exception error) => error switch
    {
        HttpRequestException => true,
        OperationCanceledException => true,
        _ => error.Data["StoreHttpStatus"] is int status && (status is 408 or 409 or 429 || status >= 500),
    };

    public static bool CanResumeJournal(bool localAllowed, bool peerAllowed, bool sameRequest,
        bool paused, bool finished, bool journalHealthy, bool localReady, bool peerReady) =>
        localAllowed && peerAllowed && sameRequest && paused && !finished && journalHealthy && localReady && peerReady;
}
