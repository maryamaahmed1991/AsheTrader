using AsheTrader.Core.Store;
using Newtonsoft.Json;

namespace AsheTrader.Core.Tests;

public sealed class FriendRecoveryStateTests
{
    [Fact]
    public void EndingCanFinishItsReceiptWhileGameplayRemainsExplicitlyPaused()
    {
        var state = new FriendRecoveryState();
        state.Block("Old inventory check failed.");
        state.Pause();
        state = JsonConvert.DeserializeObject<FriendRecoveryState>(JsonConvert.SerializeObject(state))!;
        Assert.True(state.CanFinalize);
        Assert.False(state.CanRun);
        Assert.True(state.UserPaused);
    }

    [Fact]
    public void FinalizationFailureSurvivesReloadAndNeedsExplicitRetry()
    {
        var state = new FriendRecoveryState();
        state.Pause();
        state.BlockFinalization("The publisher credential needs reconnecting.");
        state = JsonConvert.DeserializeObject<FriendRecoveryState>(JsonConvert.SerializeObject(state))!;
        Assert.False(state.CanFinalize);
        Assert.False(state.CanRun);
        Assert.Equal("The publisher credential needs reconnecting.", state.FinalizationAttentionReason);
        state.Resume();
        Assert.True(state.CanFinalize);
        Assert.Empty(state.FinalizationAttentionReason);
    }

    [Fact]
    public void ExistingPausedSettingsPermitOnlyTerminalCleanupUntilContinued()
    {
        var state = JsonConvert.DeserializeObject<FriendRecoveryState>("{\"UserPaused\":true,\"AttentionReason\":\"Old menu failure\"}")!;
        Assert.True(state.CanFinalize);
        Assert.False(state.CanRun);
    }

    [Fact]
    public void UserPauseAndAttentionSurviveReloadUntilExplicitResume()
    {
        var state = new FriendRecoveryState();
        Assert.True(state.CanRun);
        state.Pause();
        state.Block("Inventory evidence disagrees.");
        state = JsonConvert.DeserializeObject<FriendRecoveryState>(JsonConvert.SerializeObject(state))!;
        Assert.True(state.UserPaused);
        Assert.False(state.CanRun);
        Assert.Equal("Inventory evidence disagrees.", state.AttentionReason);
        state.Resume();
        Assert.True(state.CanRun);
        Assert.False(state.UserPaused);
    }

    [Fact]
    public void LostClaimResponseCanOnlyRecoverThePersistedRequest()
    {
        var id = Guid.NewGuid();
        var state = new FriendRecoveryState { PendingClaimId = id };
        state = JsonConvert.DeserializeObject<FriendRecoveryState>(JsonConvert.SerializeObject(state))!;
        Assert.True(state.CanRestoreClaim(id, null));
        Assert.False(state.CanRestoreClaim(Guid.NewGuid(), null));
        state.PendingClaimId = null;
        Assert.False(state.CanRestoreClaim(id, null));
        Assert.True(state.CanRestoreClaim(id, id));
    }

    [Theory]
    [InlineData(1, 5000)]
    [InlineData(2, 10000)]
    [InlineData(3, 20000)]
    [InlineData(4, 40000)]
    [InlineData(5, 60000)]
    [InlineData(int.MaxValue, 60000)]
    public void RecoveryBacksOffWithoutOverflow(int attempt, int expected) =>
        Assert.Equal(expected, FriendRecoveryState.RetryDelay(attempt));

    [Theory]
    [InlineData(401, false)]
    [InlineData(403, false)]
    [InlineData(404, false)]
    [InlineData(408, true)]
    [InlineData(409, true)]
    [InlineData(429, true)]
    [InlineData(500, true)]
    [InlineData(503, true)]
    public void ServiceRecoveryDistinguishesAccessFailuresFromTransientErrors(int status, bool retry)
    {
        var error = new InvalidOperationException("Sanitized remote error");
        error.Data["StoreHttpStatus"] = status;
        Assert.Equal(retry, FriendRecoveryState.IsTransientServiceFailure(error));
    }

    [Fact]
    public void NetworkTimeoutsRetryButUnreadableLocalStateDoesNot()
    {
        Assert.True(FriendRecoveryState.IsTransientServiceFailure(new HttpRequestException()));
        Assert.True(FriendRecoveryState.IsTransientServiceFailure(new TaskCanceledException()));
        Assert.False(FriendRecoveryState.IsTransientServiceFailure(new IOException()));
        Assert.False(FriendRecoveryState.IsTransientServiceFailure(new InvalidDataException()));
    }

    [Fact]
    public void EveryReadinessConditionIsRequiredAndFinishedJobsNeverResume()
    {
        Assert.True(FriendRecoveryState.CanResumeJournal(true, true, true, true, false, true, true, true));
        for (var missing = 0; missing < 8; missing++)
        {
            var flags = new[] { true, true, true, true, false, true, true, true };
            flags[missing] = !flags[missing];
            Assert.False(FriendRecoveryState.CanResumeJournal(flags[0], flags[1], flags[2], flags[3], flags[4], flags[5], flags[6], flags[7]));
        }
    }
}
