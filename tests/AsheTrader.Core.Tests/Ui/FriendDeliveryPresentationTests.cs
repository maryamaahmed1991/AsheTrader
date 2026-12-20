using AsheTrader.Core.Ui;

namespace AsheTrader.Core.Tests.Ui;

public sealed class FriendDeliveryPresentationTests
{
    [Theory]
    [InlineData("completed", "Ended", "Ended")]
    [InlineData("completed", "Completed", "Delivered")]
    [InlineData("active", "Ended", "Delivering")]
    [InlineData("cancelled", null, "Cancelled")]
    public void FinalizedOrderRetainsEndedOutcomeInsteadOfClaimingItWasDelivered(string state, string? outcome, string label)
    {
        Assert.Equal(label, FriendDeliveryPresentation.OrderLabel(state, outcome));
    }

    [Fact]
    public void EndedRequestShowsStopAcknowledgmentInsteadOfRecoveryOrStalePause()
    {
        var view = FriendDeliveryPresentation.Create(new()
        {
            Finalizing = true, EndedByUser = true, WaitingForStop = true,
            MatchingRunPaused = true, AutomaticRecoveryEnabled = true,
            Status = "Friend requests paused.",
        });
        Assert.True(view.Finalizing);
        Assert.Equal(ActivityState.Waiting, view.State);
        Assert.Equal("ENDING DELIVERY", view.Label);
        Assert.Contains("will not restart", view.Detail);
        Assert.DoesNotContain("paused", view.Detail);
    }

    [Fact]
    public void OrdinaryPairedConnectionDoesNotMakeAnUnattachedRequestLookActive()
    {
        var view = FriendDeliveryPresentation.Create(new()
        {
            HostedSessionConnected = false, AutomaticRecoveryEnabled = true,
            Status = "Friend requests paused.",
        });
        Assert.Equal(ActivityState.Waiting, view.State);
        Assert.Equal("CONNECTING", view.Label);
        Assert.DoesNotContain("paused", view.Detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinishedRequestHasFinalizationStatusEvenWithSavedPause(bool endedByUser)
    {
        var view = FriendDeliveryPresentation.Create(new()
        {
            Finalizing = true, EndedByUser = endedByUser, UserPaused = true,
            Status = "Old status",
        });
        Assert.True(view.Finalizing);
        Assert.Equal(ActivityState.Waiting, view.State);
        Assert.Equal("FINALIZING", view.Label);
        Assert.Contains("receipt", view.Detail);
    }

    [Fact]
    public void FinalizationFailureIsVisibleWithoutOfferingGameplayResume()
    {
        var view = FriendDeliveryPresentation.Create(new()
        {
            Finalizing = true, Attention = "Could not publish the final receipt.",
        });
        Assert.True(view.Finalizing);
        Assert.Equal(ActivityState.Attention, view.State);
        Assert.Equal("Could not publish the final receipt.", view.Detail);
    }

    [Fact]
    public void FinalizationUsesTheActualAdmissionOrReceiptWaitReason()
    {
        var view = FriendDeliveryPresentation.Create(new()
        {
            Finalizing = true, EndedByUser = true,
            WaitReason = "Waiting for this client's current task to finish before closing the ended delivery.",
            Status = "Friend requests paused.",
        });
        Assert.Equal(ActivityState.Waiting, view.State);
        Assert.Contains("current task", view.Detail);
        Assert.DoesNotContain("Publishing", view.Detail);
    }

    [Fact]
    public void ExplicitFinalizationStopRemainsVisibleEvenWithoutAnErrorDetail()
    {
        var view = FriendDeliveryPresentation.Create(new() { Finalizing = true, NeedsReconnect = true });
        Assert.Equal(ActivityState.Attention, view.State);
        Assert.True(view.Finalizing);
        Assert.Contains("will not restart", view.Detail);
    }

    [Fact]
    public void OnlyMatchingUnfinishedPausedRunAppearsAsRecovering()
    {
        var state = new FriendDeliveryDisplayState
        {
            HostedSessionConnected = true, AutomaticRecoveryEnabled = true,
            MatchingRunPaused = true,
        };
        Assert.Equal(ActivityState.Recovering, FriendDeliveryPresentation.Create(state).State);
        Assert.Equal(ActivityState.Working, FriendDeliveryPresentation.Create(state with { MatchingRunPaused = false }).State);
        Assert.Equal(ActivityState.Waiting, FriendDeliveryPresentation.Create(state with { HostedSessionConnected = false }).State);
    }

    [Fact]
    public void ManualPauseAndAttentionTakePriorityOverReconnect()
    {
        var state = new FriendDeliveryDisplayState { UserPaused = true, NeedsReconnect = true };
        Assert.Equal(ActivityState.Paused, FriendDeliveryPresentation.Create(state).State);
        var attention = FriendDeliveryPresentation.Create(state with { Attention = "Resolve the current dialog." });
        Assert.Equal(ActivityState.Attention, attention.State);
        Assert.Equal("Resolve the current dialog.", attention.Detail);
    }

    [Fact]
    public void QueuedRequestShowsWaitingForSupplier()
    {
        var view = FriendDeliveryPresentation.Create(new() { Queued = true });
        Assert.Equal(ActivityState.Waiting, view.State);
        Assert.Equal("QUEUED", view.Label);
    }
}
