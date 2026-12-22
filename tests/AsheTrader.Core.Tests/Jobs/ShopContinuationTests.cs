using AsheTrader.Core.Jobs;
using AsheTrader.Workflow;
using AsheTrader.Workflow.Native;
using static AsheTrader.Core.Tests.Jobs.JobPlannerTests;

namespace AsheTrader.Core.Tests.Jobs;

public sealed class ShopContinuationTests
{
    private static WorkflowService Start(int count = 6, uint receivingSlots = 140, uint hold = 0,
        bool shop = true, bool remoteSender = false)
    {
        var provider = new SimulatedCharacter { Id = 1, PeerId = PeerA, BagSlotLimit = 140, BagLimit = uint.MaxValue };
        var recipient = new SimulatedCharacter { Id = 2, PeerId = PeerB, BagSlotLimit = receivingSlots,
            BagLimit = uint.MaxValue, Retainers = new() { [1002] = 0 } };
        var items = new List<TransferJobDefinition>();
        for (uint i = 0; i < count; i++)
        {
            var id = 5530 + i;
            var hq = i == 1;
            provider.Inventory(id, hq).Bags = 12 * 99 + hold;
            items.Add(new() { ItemId = id, HighQuality = hq, Sources = [1], QuantityMode = JobQuantityMode.DeliverAmount,
                SourceHoldQuantity = hold, Recipients = [new() { CharacterId = 2, Quantity = 12 * 99 }] });
        }
        var service = new WorkflowService(remoteSender ? PeerB : PeerA, remoteSender ? PeerA : PeerB, provider, recipient);
        var job = new SavedTransferJob { Definition = items[0], AdditionalItems = items.Skip(1).ToList(),
            Meeting = new() { TerritoryId = 20, AetheryteId = 30 } };
        if (shop) service.StartShopForTest(job);
        else service.StartJob(job);
        return service;
    }

    private static SimulatedCommandTrace[] FirstGap(WorkflowService service) =>
        service.Trace.SkipWhile(c => c.Kind != WorkerCommandKind.SendBatch).Skip(1)
            .TakeWhile(c => c.Kind != WorkerCommandKind.SendBatch).ToArray();

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void SamePairOnlyNeedsPreviewAndReceiverReadyBetweenWindows(int itemCount)
    {
        var service = Start(itemCount);
        service.RunToTerminal();
        Assert.True(service.Run!.CompletedNormally, service.LastError);
        Assert.Equal((12 * itemCount + 4) / 5, service.MixedTrades.Count);
        Assert.Equal([WorkerCommandKind.PreviewBatch, WorkerCommandKind.ReceiveBatch], FirstGap(service).Select(c => c.Kind));
        var windows = service.Trace.SkipWhile(c => c.Kind != WorkerCommandKind.SendBatch)
            .TakeWhile(c => c.Kind != WorkerCommandKind.EnableAutoRetainer);
        Assert.DoesNotContain(windows, c => c.Kind == WorkerCommandKind.Game && c.Operation == GameOperationKind.Inspect);
        Assert.Equal(service.MixedTrades.Count - 1, service.Diagnostics.Count(s => s.Contains("using verified settlement inventory")));
        foreach (var item in service.Run.Job.ItemDefinitions)
            Assert.Equal(12U * 99, service.Characters[2].Inventory(item.ItemId, item.HighQuality).Bags);
    }

    [Fact]
    public void RemoteSenderMustProveEveryCarriedItemBeforeSkippingInspections()
    {
        var service = Start(6, shop: false, remoteSender: true);
        service.RunUntil(_ => service.MixedTrades.Count == 2);
        Assert.Contains(FirstGap(service), c => c.Kind == WorkerCommandKind.Game && c.Operation == GameOperationKind.Inspect);
    }

    [Theory]
    [InlineData(false, 6)]
    [InlineData(true, 2)]
    public void DirectPairedTransfersReuseVerifiedCountsInBothDirections(bool remoteSender, int count)
    {
        var service = Start(count, shop: false, remoteSender: remoteSender);
        service.RunToTerminal();
        Assert.True(service.Run!.CompletedNormally, service.LastError);
        Assert.Equal([WorkerCommandKind.PreviewBatch, WorkerCommandKind.ReceiveBatch], FirstGap(service).Select(c => c.Kind));
        Assert.Equal((12 * count + 4) / 5, service.MixedTrades.Count);
        foreach (var item in service.Run.Job.ItemDefinitions)
            Assert.Equal(12U * 99, service.Characters[2].Inventory(item.ItemId, item.HighQuality).Bags);
    }

    [Fact]
    public void RemovingStockDuringReceiverHandshakeCannotSpendPersonalHold()
    {
        var service = Start(1, hold: 100);
        service.RunUntil(run => run.Step == CoordinatorStep.SendBatch && service.MixedTrades.Count == 1);
        // There is still enough to send all 495 agreed units, but doing so would leave only 90.
        service.Characters[1].Inventory(5530).Bags = 585;
        service.Tick();
        Assert.Contains("Personal Hold preserved", service.LastError);
        Assert.Single(service.MixedTrades);
        Assert.Equal(585U, service.Characters[1].Inventory(5530).Bags);
    }

    [Fact]
    public void OlderRecipientStillUsesFullLiveInspection()
    {
        var service = Start();
        service.OmitSettlementSlots = true;
        service.RunUntil(_ => service.MixedTrades.Count == 2);
        Assert.Equal(6, FirstGap(service).Count(c => c.Kind == WorkerCommandKind.Game
            && c.CharacterId == 2 && c.Operation == GameOperationKind.Inspect));
    }

    [Fact]
    public void FourRemainingSlotsRequireRealMergeAndSpaceObservations()
    {
        var service = Start(2, 9);
        service.RunUntil(_ => service.MixedTrades.Count == 2);
        Assert.Contains(FirstGap(service), c => c.Kind == WorkerCommandKind.Game && c.CharacterId == 2
            && c.Operation == GameOperationKind.Inspect);
        Assert.True(service.MixedTrades[1].Items.Sum(line => line.Quantity) <= 4 * 99);
    }

    [Fact]
    public void SameSessionRecoveryCannotReusePrePauseSettlement()
    {
        var service = Start();
        service.RunUntil(run => run.Step == CoordinatorStep.AwaitTrade && run.Pending.All(p => p.Response != null));
        service.PauseForTest();
        service.Resume();
        service.RunUntil(_ => service.MixedTrades.Count == 2);
        Assert.Contains(FirstGap(service), c => c.Kind == WorkerCommandKind.Game && c.Operation == GameOperationKind.Inspect);
    }

    [Fact]
    public void ReplayedCommandCannotSupplyTheFastContinuation()
    {
        var service = Start();
        service.RunUntil(run => run.Step == CoordinatorStep.AwaitTrade && run.Pending.All(p => p.Response != null));
        var saved = Newtonsoft.Json.JsonConvert.DeserializeObject<CoordinatorRun>(service.SavedJson)!;
        Assert.All(saved.Pending, p => Assert.Null(p.LiveIssuedAt));
        service.Run!.Pending = saved.Pending;
        service.RunUntil(_ => service.MixedTrades.Count == 2);
        Assert.Contains(FirstGap(service), c => c.Kind == WorkerCommandKind.Game && c.Operation == GameOperationKind.Inspect);
    }

    [Fact]
    public void LiveReceiverCountsPartialStacksByQualityAndSharesEmptySlots()
    {
        InventoryStack[] bags = [new(0, 0, 5530, false, 90, 99, true), new(0, 1, 5530, true, 20, 99, false)];
        TradeLine[] lines = [new() { ItemId = 5530, Quantity = 9 }, new() { ItemId = 5530, HighQuality = true, Quantity = 1 }];
        Assert.True(TradePlanner.CanFitIncoming(lines, bags, 1, _ => 99));
        Assert.False(TradePlanner.CanFitIncoming(lines, bags, 0, _ => 99));
        lines[0].Quantity++;
        Assert.False(TradePlanner.CanFitIncoming(lines, bags, 1, _ => 99));
        Assert.True(TradePlanner.CanFitIncoming(lines, bags, 2, _ => 99));
    }
}
