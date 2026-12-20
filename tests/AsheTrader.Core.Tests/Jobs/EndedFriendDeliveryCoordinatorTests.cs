using System.Reflection;
using AsheTrader.Core.Jobs;
using AsheTrader.Core.Store;
using AsheTrader.Workflow;
using Newtonsoft.Json;
using static AsheTrader.Core.Tests.Jobs.JobPlannerTests;

namespace AsheTrader.Core.Tests.Jobs;

public sealed class EndedFriendDeliveryCoordinatorTests
{
    private static (WorkflowService Service, FriendOrder Order) StartDelivery()
    {
        var service = new WorkflowService(PeerA, PeerB,
            new() { Id = 1, PeerId = PeerA, Bags = 12_000, BagLimit = 20_000, StackSize = 999 },
            new() { Id = 2, PeerId = PeerB, BagLimit = 20_000, StackSize = 999 });
        var order = new FriendOrder(Guid.NewGuid(), "source", "reader", PeerA, PeerB,
            new("2", "Recipient", "Home World"), [new(10155, "Ceruleum Tank", false, 8_000)],
            "active", DateTimeOffset.UtcNow, null);
        var template = new SavedTransferJob
        {
            Definition = Job([1], (2, 8_000)),
            Meeting = new() { TerritoryId = 20, AetheryteId = 30 },
        };
        var job = FriendTransferPolicy.Build(order, template, [1]);
        // Invoke the same production entry point used by StartFriendDelivery;
        // the harness replaces only persistence, transport, and native actions.
        typeof(WorkflowService).GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(service, [job, false, order.Id, "Friend request", order.Id]);
        return (service, order);
    }

    private static EndedFriendRunIdentity Identity(CoordinatorRun run) => new(run.RunId,
        run.Job.Definition.Id, run.FriendRequestId, run.ScheduleOccurrenceId,
        run.Step == CoordinatorStep.Finished, run.EndedByUser, run.CompletedNormally);

    [Fact]
    public void RealEndedFriendJournalMatchesCleanupIdentityAndCannotResumeAfterReload()
    {
        var (service, order) = StartDelivery();
        service.EndPausedJob();
        var archive = Identity(service.Run!);
        var actions = service.Trace.Count;
        service.SimulateCoordinatorRestart();
        var restored = Identity(service.Run!);

        Assert.True(FriendDeliveryCleanupPolicy.IsMatchingStopArchive(order, PeerA, restored,
            archive.RunId, archive.JobId, PeerA, true, archive));
        Assert.True(FriendDeliveryCleanupPolicy.CanRestoreTransport(order, PeerA, restored, true, true, false));
        service.Resume();
        service.Tick();
        service.PumpCompletionForTest();

        Assert.Equal(CoordinatorStep.Finished, service.Run!.Step);
        Assert.True(service.Run.EndedByUser);
        Assert.Equal(actions, service.Trace.Count);
        Assert.Empty(service.AutoRetainerRequests);
        Assert.Empty(service.AutoRetainerPauseRequests);
    }

    [Fact]
    public void EndedPartialDeliveryKeepsConfirmedReceiptAcrossRepeatedResumeAndReload()
    {
        var (service, order) = StartDelivery();
        service.RunUntil(run => run.Journal is { } journal
            && new TransferJobLedger(journal).DeliveredTo(2) > 0);
        var delivered = new TransferJobLedger(service.Run!.Journal!).DeliveredTo(2);
        Assert.InRange(delivered, 1UL, 7_999UL);
        service.EndPausedJob();
        var expected = JsonConvert.SerializeObject(TradeHistoryProjection.Create(service.Run));
        var actions = service.Trace.Count;
        var arPauses = service.AutoRetainerPauseRequests.Values.Sum();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            service.SimulateCoordinatorRestart();
            service.Resume();
            service.Tick();
            service.PumpCompletionForTest();
            Assert.True(FriendDeliveryCleanupPolicy.IsEndedSupplierRun(order, PeerA, Identity(service.Run!)));
            Assert.Equal(expected, JsonConvert.SerializeObject(TradeHistoryProjection.Create(service.Run!)));
        }

        var receipt = TradeHistoryProjection.Create(service.Run!);
        Assert.Equal("Ended", receipt.Outcome);
        var item = Assert.Single(receipt.Items);
        Assert.Equal(delivered, item.Delivered);
        Assert.Equal(8_000UL - delivered, item.Shortage);
        Assert.Equal(actions, service.Trace.Count);
        Assert.Equal(arPauses, service.AutoRetainerPauseRequests.Values.Sum());
        Assert.Empty(service.AutoRetainerRequests);
    }
}
