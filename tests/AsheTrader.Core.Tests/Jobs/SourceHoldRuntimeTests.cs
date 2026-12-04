using AsheTrader.Core.Jobs;
using AsheTrader.Workflow;
using AsheTrader.Workflow.Native;
using static AsheTrader.Core.Tests.Jobs.JobPlannerTests;

namespace AsheTrader.Core.Tests.Jobs;

public sealed class SourceHoldRuntimeTests
{
    [Theory]
    [InlineData(600U, 500UL, 0UL, 0UL, 0UL, 0UL, 100U)]
    [InlineData(500U, 500UL, 0UL, 0UL, 0UL, 0UL, 0U)]
    [InlineData(100U, 500UL, 0UL, 0UL, 0UL, 0UL, 0U)]
    [InlineData(500U, 500UL, 1000UL, 500UL, 0UL, 0UL, 500U)]
    [InlineData(500U, 500UL, 1000UL, 800UL, 0UL, 0UL, 200U)]
    [InlineData(500U, 500UL, 1000UL, 800UL, 100UL, 0UL, 300U)]
    [InlineData(500U, 500UL, 1000UL, 800UL, 100UL, 100UL, 400U)]
    [InlineData(500U, 500UL, 1000UL, 1500UL, 0UL, 0UL, 0U)]
    [InlineData(500U, 0UL, 0UL, 0UL, 0UL, 0UL, 500U)]
    public void CarriedAllowanceUsesOnlyRemainingRetainersAndJobOwnedCargo(uint bags, ulong hold,
        ulong cachedRetainers, ulong withdrawn, ulong deposited, ulong packedCargo, uint expected)
    {
        Assert.Equal(expected, SourceHoldRuntimePolicy.AvailableCarried(bags, hold,
            cachedRetainers, withdrawn, deposited, packedCargo));
    }

    [Fact]
    public void ReserveArithmeticDoesNotOverflowOnLargeStoredBalances()
    {
        Assert.Equal(uint.MaxValue, SourceHoldRuntimePolicy.AvailableCarried(uint.MaxValue,
            ulong.MaxValue, ulong.MaxValue, 0, ulong.MaxValue, ulong.MaxValue));
        Assert.Equal(0U, SourceHoldRuntimePolicy.AvailableCarried(uint.MaxValue,
            ulong.MaxValue, 0, ulong.MaxValue, 0));
    }

    [Fact]
    public void SingleItemObservedLossTradesOnlySurplusThenStopsBeforeHeldStock()
    {
        var provider = Sim(1, PeerA, 1000);
        var recipient = Sim(2, PeerB);
        var item = Job([1], (2, 500));
        item.SourceHoldQuantity = 500;
        var service = new WorkflowService(PeerA, PeerB, provider, recipient)
        { DeferGameCommand = command => command.Operation.Kind == GameOperationKind.Login && command.Operation.CharacterId == 1 };
        service.StartJob(Saved(item));
        service.RunUntil(_ => service.DeferredGameCommands.Count == 1);
        Assert.Equal(500UL, service.Run!.Journal!.Plan.ProtectedStock[1]);

        provider.Bags = 600; // External use after discovery, visible to the existing preparation inspection.
        service.DeferGameCommand = null;
        service.ReleaseDeferredGameCommand(Assert.Single(service.DeferredGameCommands).Id);
        service.RunToTerminal();

        Assert.True(service.Run.Paused);
        Assert.Contains("Personal Hold preserved", service.LastError);
        Assert.Equal(service.LastError, service.AutomaticFriendRecoveryBlockReasonForTest);
        Assert.Equal(100U, Assert.Single(service.Trades).Quantity);
        Assert.Equal(500U, provider.Bags);
        Assert.Equal(100U, recipient.Bags);
        Assert.Single(service.Trace, command => command.Kind == WorkerCommandKind.PreviewBatch);
        Assert.DoesNotContain(service.Trace, command => command.Operation == GameOperationKind.ScanRetainers);
    }

    [Fact]
    public void MixedItemVisitCapsOnlyTheAffectedItemAndPreservesEachHold()
    {
        var provider = Sim(1, PeerA, 1000);
        provider.OtherItems[new(200, false)] = new() { Bags = 50, Retainers = new() { [1001] = 0 } };
        var recipient = Sim(2, PeerB);
        var fuel = Job([1], (2, 500));
        fuel.SourceHoldQuantity = 500;
        var coke = Job([1], (2, 30));
        coke.ItemId = 200;
        coke.SourceHoldQuantity = 20;
        var service = new WorkflowService(PeerA, PeerB, provider, recipient)
        { DeferGameCommand = command => command.Operation.Kind == GameOperationKind.Login && command.Operation.CharacterId == 1 };
        service.StartJob(Saved(fuel, coke));
        service.RunUntil(_ => service.DeferredGameCommands.Count == 1);
        Assert.True(service.Run!.VisitMode);

        provider.Bags = 600;
        service.DeferGameCommand = null;
        service.ReleaseDeferredGameCommand(Assert.Single(service.DeferredGameCommands).Id);
        service.RunToTerminal();

        Assert.True(service.Run.Paused);
        Assert.Contains("Personal Hold preserved", service.LastError);
        Assert.Equal(service.LastError, service.AutomaticFriendRecoveryBlockReasonForTest);
        var trade = Assert.Single(service.MixedTrades);
        Assert.Equal(100U, Assert.Single(trade.Items, item => item.ItemId == 10155).Quantity);
        Assert.Equal(30U, Assert.Single(trade.Items, item => item.ItemId == 200).Quantity);
        Assert.Equal(500U, provider.Bags);
        Assert.Equal(20U, provider.Inventory(200).Bags);
        Assert.DoesNotContain(service.Trace, command => command.Operation == GameOperationKind.ScanRetainers);
    }

    [Fact]
    public void RetainerReserveDoesNotReduceAValidWithdrawalTwice()
    {
        var provider = Sim(1, PeerA, 0, 1000);
        var recipient = Sim(2, PeerB);
        var item = Job([1], (2, 500));
        item.SourceHoldQuantity = 500;
        var service = new WorkflowService(PeerA, PeerB, provider, recipient);
        service.StartJob(Saved(item));
        service.RunToTerminal();

        Assert.False(service.Run!.Paused, service.LastError);
        Assert.Equal(CoordinatorStep.Finished, service.Run.Step);
        Assert.Equal(500U, recipient.Bags);
        Assert.Equal(500U, provider.RetainerTotal);
        Assert.Equal(500UL, service.Run.Withdrawn[1]);
        Assert.Single(service.Trace, command => command.Operation == GameOperationKind.Withdraw);
        Assert.DoesNotContain(service.Trace, command => command.Operation == GameOperationKind.ScanRetainers);
    }

    [Fact]
    public void RelayDoesNotApplyItsOwnProviderHoldToForwardedCargo()
    {
        var item = Job([1, 3], (2, 500));
        item.SourceHoldQuantity = 100;
        item.RelayCharacters[PeerB] = 3;
        var provider = Sim(1, PeerA, 500);
        var relay = Sim(3, PeerB, 100);
        var recipient = Sim(2, PeerA);
        var service = new WorkflowService(PeerA, PeerB, provider, relay, recipient);
        service.StartJob(Saved(item));
        service.RunToTerminal();

        Assert.False(service.Run!.Paused, service.LastError);
        Assert.Equal(CoordinatorStep.Finished, service.Run.Step);
        Assert.Equal(500U, recipient.Bags);
        Assert.Equal(100UL, provider.Total + relay.Total);
    }

    private static SimulatedCharacter Sim(ulong id, Guid peer, uint bags = 0, uint stored = 0) => new()
    {
        Id = id, PeerId = peer, Bags = bags, BagLimit = 2000, BagSlotLimit = 20, StackSize = 999,
        Retainers = new() { [id + 1000] = stored },
    };

    private static SavedTransferJob Saved(TransferJobDefinition first, params TransferJobDefinition[] others) => new()
    {
        Definition = first, AdditionalItems = others.ToList(),
        Meeting = new() { WorldId = 10, TerritoryId = 20, AetheryteId = 30, X = 1, Y = 2, Z = 3 },
    };
}
