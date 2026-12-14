using AsheTrader.Core;

namespace AsheTrader.Core.Tests.Integrations;

public sealed class RetainerListExitGateTests
{
    private static RetainerListExitState BareList => new()
    {
        ExpectedCharacterId = 7, CharacterId = 7, TerritoryId = 129,
        PlayerReady = true, ListVisible = true, ListReady = true, BellOccupied = true,
        AutoRetainerReady = true,
    };

    private static RetainerListExitState Clear => BareList with { ListVisible = false, ListReady = false, BellOccupied = false };

    [Fact]
    public void NoListPreservesImmediateFastPathAndLeavesOtherWindowsToTheCaller()
    {
        var gate = new RetainerListExitGate();
        Assert.Equal(RetainerListExitDecision.Inactive, gate.Observe(0, Clear));
        Assert.Equal(RetainerListExitDecision.Inactive, gate.Observe(100_000,
            Clear with { Numeric = true, BellOccupied = true, PlayerReady = false, AutoRetainerBusy = true }));
        Assert.False(gate.Started);
        Assert.Equal(0, gate.Attempts);
    }

    [Fact]
    public void ReportedBareListClosesThenWaitsForTheBellAndStableClearState()
    {
        var gate = new RetainerListExitGate();
        Assert.Equal(RetainerListExitDecision.CloseList, gate.Observe(0, BareList));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(300, Clear with { BellOccupied = true }));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(900, Clear with { BellOccupied = true }));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(1000, Clear));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(1249, Clear));
        Assert.Equal(RetainerListExitDecision.Complete, gate.Observe(1250, Clear));
        Assert.Equal(1, gate.Attempts);
    }

    [Fact]
    public void ReappearingListResetsTheStableClearInterval()
    {
        var gate = new RetainerListExitGate();
        gate.Observe(0, BareList);
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(100, Clear));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(300, BareList));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(350, Clear));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(599, Clear));
        Assert.Equal(RetainerListExitDecision.Complete, gate.Observe(600, Clear));
    }

    [Fact]
    public void CloseRequestsAreThrottledAndLimitedWhileExitObservationRemainsBounded()
    {
        var gate = new RetainerListExitGate();
        Assert.Equal(RetainerListExitDecision.CloseList, gate.Observe(100, BareList));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(1099, BareList));
        Assert.Equal(RetainerListExitDecision.CloseList, gate.Observe(1100, BareList));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(2099, BareList));
        Assert.Equal(RetainerListExitDecision.CloseList, gate.Observe(2100, BareList));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(3100, BareList));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(20_099, BareList));
        Assert.Equal(RetainerListExitDecision.TimedOut, gate.Observe(20_100, BareList));
        Assert.Equal(3, gate.Attempts);
        Assert.Equal(RetainerListExitDecision.TimedOut, gate.Observe(20_101, Clear));
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("inventory")]
    [InlineData("progress")]
    [InlineData("talk")]
    [InlineData("quantity")]
    [InlineData("trade")]
    [InlineData("confirmation")]
    public void InterferingUiBlocksBeforeAnyCloseAndCannotBeIgnoredAfterItDisappears(string window)
    {
        var gate = new RetainerListExitGate();
        Assert.Equal(RetainerListExitDecision.Blocked, gate.Observe(0, WithWindow(BareList, window)));
        Assert.Equal(RetainerListExitDecision.Blocked, gate.Observe(1000, BareList));
        Assert.Equal(0, gate.Attempts);
        Assert.NotEmpty(gate.Reason);
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("inventory")]
    [InlineData("progress")]
    [InlineData("talk")]
    [InlineData("quantity")]
    [InlineData("trade")]
    [InlineData("confirmation")]
    public void InterferingUiDuringExitBlocksEvenAfterTheListIsGone(string window)
    {
        var gate = new RetainerListExitGate();
        gate.Observe(0, BareList);
        Assert.Equal(RetainerListExitDecision.Blocked, gate.Observe(500, WithWindow(Clear, window)));
        Assert.Equal(RetainerListExitDecision.Blocked, gate.Observe(1000, Clear));
        Assert.Equal(1, gate.Attempts);
    }

    [Theory]
    [InlineData("player")]
    [InlineData("loading list")]
    [InlineData("cutscene")]
    [InlineData("unavailable AR")]
    [InlineData("busy AR")]
    [InlineData("AR multi mode")]
    [InlineData("Lifestream")]
    public void ReadinessAndServiceWaitNeverDispatchUntilReady(string unavailable)
    {
        var gate = new RetainerListExitGate();
        var waiting = Unavailable(BareList, unavailable);
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(0, waiting));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(1000, waiting));
        Assert.Equal(0, gate.Attempts);
        Assert.Equal(RetainerListExitDecision.CloseList, gate.Observe(1500, BareList));
        Assert.Equal(1, gate.Attempts);
    }

    [Fact]
    public void InitialServiceWaitUsesTheSameTwentySecondDeadline()
    {
        var gate = new RetainerListExitGate();
        var waiting = BareList with { AutoRetainerBusy = true };
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(0, waiting));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(19_999, waiting));
        Assert.Equal(RetainerListExitDecision.TimedOut, gate.Observe(20_000, BareList));
        Assert.Equal(0, gate.Attempts);
    }

    [Theory]
    [InlineData("player")]
    [InlineData("cutscene")]
    [InlineData("unavailable AR")]
    [InlineData("busy AR")]
    [InlineData("AR multi mode")]
    [InlineData("Lifestream")]
    public void ReadinessLossResetsTheExitStabilityInterval(string unavailable)
    {
        var gate = new RetainerListExitGate();
        gate.Observe(0, BareList);
        gate.Observe(100, Clear);
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(300, Unavailable(Clear, unavailable)));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(1000, Clear));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(1249, Clear));
        Assert.Equal(RetainerListExitDecision.Complete, gate.Observe(1250, Clear));
        Assert.Equal(1, gate.Attempts);
    }

    [Fact]
    public void InitialLoadingWaitDoesNotBindAnUnavailableCharacter()
    {
        var gate = new RetainerListExitGate();
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(0,
            BareList with { CharacterId = 0, TerritoryId = 0, PlayerReady = false }));
        Assert.Equal(RetainerListExitDecision.CloseList, gate.Observe(1000, BareList));
        Assert.Equal(1, gate.Attempts);
    }

    [Fact]
    public void DifferentRequestedCharacterIsRejectedBeforeClosingAnything()
    {
        var gate = new RetainerListExitGate();
        Assert.Equal(RetainerListExitDecision.Blocked, gate.Observe(0, BareList with { ExpectedCharacterId = 9 }));
        Assert.Equal(0, gate.Attempts);
    }

    [Theory]
    [InlineData(8UL, 129U)]
    [InlineData(7UL, 130U)]
    [InlineData(0UL, 0U)]
    public void OriginCharacterAndTerritoryCannotChangeAfterBinding(ulong character, uint territory)
    {
        var gate = new RetainerListExitGate();
        gate.Observe(0, BareList);
        Assert.Equal(RetainerListExitDecision.Blocked, gate.Observe(1000, Clear with
        {
            ExpectedCharacterId = character, CharacterId = character, TerritoryId = territory,
        }));
        Assert.Equal(RetainerListExitDecision.Blocked, gate.Observe(2000, Clear));
        Assert.Equal(1, gate.Attempts);
    }

    [Fact]
    public void NaturalClosureWhileServicesSettleDoesNotRequireACloseCallback()
    {
        var gate = new RetainerListExitGate();
        gate.Observe(0, BareList with { AutoRetainerBusy = true });
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(1000, Clear));
        Assert.Equal(RetainerListExitDecision.Complete, gate.Observe(1250, Clear));
        Assert.Equal(0, gate.Attempts);
    }

    [Fact]
    public void CutsceneSuspensionExtendsDeadlineAndThrottleButRequiresFreshClearObservations()
    {
        var gate = new RetainerListExitGate();
        gate.Observe(0, BareList);
        gate.Observe(100, Clear);
        gate.Suspend(30_000);
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(30_500, BareList));
        Assert.Equal(RetainerListExitDecision.CloseList, gate.Observe(31_000, BareList));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(49_000, Clear));
        Assert.Equal(RetainerListExitDecision.Wait, gate.Observe(49_249, Clear));
        Assert.Equal(RetainerListExitDecision.Complete, gate.Observe(49_250, Clear));
        Assert.Equal(2, gate.Attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetClearsTerminalStateAttemptsAndOrigin(bool complete)
    {
        var gate = new RetainerListExitGate();
        gate.Observe(0, BareList);
        if (complete)
        {
            gate.Observe(100, Clear);
            Assert.Equal(RetainerListExitDecision.Complete, gate.Observe(350, Clear));
        }
        else Assert.Equal(RetainerListExitDecision.Blocked, gate.Observe(100, BareList with { Numeric = true }));
        gate.Reset();
        Assert.False(gate.Started);
        Assert.Equal(0, gate.Attempts);
        Assert.Empty(gate.Reason);
        Assert.Equal(RetainerListExitDecision.Inactive, gate.Observe(50_000, Clear));
        Assert.Equal(RetainerListExitDecision.CloseList, gate.Observe(50_001,
            BareList with { ExpectedCharacterId = 9, CharacterId = 9, TerritoryId = 130 }));
        Assert.Equal(1, gate.Attempts);
    }

    private static RetainerListExitState WithWindow(RetainerListExitState state, string window) => window switch
    {
        "menu" => state with { RetainerMenu = true },
        "inventory" => state with { RetainerInventory = true },
        "progress" => state with { TransferProgress = true },
        "talk" => state with { Talk = true },
        "quantity" => state with { Numeric = true },
        "trade" => state with { Trade = true },
        "confirmation" => state with { Confirmation = true },
        _ => throw new ArgumentOutOfRangeException(nameof(window)),
    };

    private static RetainerListExitState Unavailable(RetainerListExitState state, string unavailable) => unavailable switch
    {
        "player" => state with { PlayerReady = false },
        "loading list" => state with { ListReady = false },
        "cutscene" => state with { Cutscene = true },
        "unavailable AR" => state with { AutoRetainerReady = false },
        "busy AR" => state with { AutoRetainerBusy = true },
        "AR multi mode" => state with { AutoRetainerMultiMode = true },
        "Lifestream" => state with { LifestreamBusy = true },
        _ => throw new ArgumentOutOfRangeException(nameof(unavailable)),
    };
}
