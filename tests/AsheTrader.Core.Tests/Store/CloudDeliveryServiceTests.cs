using AsheTrader.Core.Jobs;
using AsheTrader.Core.Store;
using AsheTrader.Store;
using AsheTrader.Workflow;
using Newtonsoft.Json;

namespace AsheTrader.Core.Tests.Store;

public sealed class CloudDeliveryServiceTests
{
    private static FriendOrder Order(string state = "active") => new(Guid.NewGuid(), "source", "reader", Guid.NewGuid(), Guid.NewGuid(),
        new("2", "Recipient", "World"), [new(10155, "Ceruleum Tank", false, 200)], state, DateTimeOffset.UtcNow, null);
    private static CoordinatorRun Run(FriendOrder order) => new()
    {
        FriendRequestId = order.Id, ScheduleOccurrenceId = order.Id, StartedAt = DateTimeOffset.UtcNow,
        Job = new() { Definition = new() { Id = order.Id, ItemId = 10155, Sources = [1], QuantityMode = JobQuantityMode.DeliverAmount,
            Recipients = [new() { CharacterId = 2, Quantity = 200 }] } },
        Step = CoordinatorStep.ScheduledStart, Status = "Preparing delivery.",
    };
    private static void PumpUntil(FriendTransferService service, Func<bool> done, int limit = 20)
    {
        for (var i = 0; i < limit && !done(); i++) service.PumpCloudForTest();
        Assert.True(done(), service.CloudStatus + " / " + service.DeliveryWaitReason);
    }

    [Fact]
    public void SupplierCannotAdvanceUntilInitialCheckpointIsAcknowledged()
    {
        var order = Order(); var run = Run(order); var api = new CloudServiceApi(order);
        var service = new FriendTransferService(api, true, run);
        Assert.False(service.CloudCanAdvance(order, run.RunId));
        service.PumpCloudForTest(); // GET launched, no callback observed yet.
        Assert.False(service.CloudCanAdvance(order, run.RunId));
        service.PumpCloudForTest(); // GET observed; initial checkpoint launched.
        Assert.Single(api.Uploads);
        Assert.False(service.CloudCanAdvance(order, run.RunId));
        service.PumpCloudForTest(); // Exact checkpoint acknowledged.
        Assert.True(service.CloudCanAdvance(order, run.RunId));
        Assert.Null(service.State.Cloud!.PendingProgress);
    }

    [Fact]
    public void PausedGuestObservesStopAndAcknowledgesOnlyAfterNativeActionsStop()
    {
        var order = Order(); var run = Run(order); var api = new CloudServiceApi(order)
        {
            Snapshot = new() { OrderId = order.Id, State = "active", RunId = run.RunId, JobId = order.Id,
                StopRequestedAt = DateTimeOffset.UtcNow, Stop = new(run.RunId, order.Id, order.GuestPeer, []) },
        };
        var service = new FriendTransferService(api, false);
        service.State.Recovery.Pause(); service.Workflow.AutoStopCompletes = false; service.Workflow.FriendWorkerIdle = false;
        service.PumpCloudForTest(); service.PumpCloudForTest();
        Assert.True(service.State.Cloud!.StopRequested);
        Assert.True(service.Workflow.StopCalls > 0);
        Assert.DoesNotContain("stopped:reader", api.Calls);
        service.Workflow.FriendWorkerIdle = true; service.Workflow.StoppedLocally = true;
        PumpUntil(service, () => api.Snapshot.GuestStoppedAt.HasValue);
        Assert.False(service.Armed);
        Assert.Null(api.Snapshot.HostStoppedAt);
        Assert.DoesNotContain("finish", api.Calls);
    }

    [Fact]
    public void ClientsCanAcknowledgeStopSequentiallyWithoutBeingOnlineTogether()
    {
        var order = Order(); var run = Run(order); var api = new CloudServiceApi(order);
        var supplier = new FriendTransferService(api, true, run);
        PumpUntil(supplier, () => supplier.CloudCanAdvance(order, run.RunId));
        supplier.StopDelivery(order);
        PumpUntil(supplier, () => api.Snapshot.HostStoppedAt.HasValue);
        supplier.PumpCloudForTest(); // Observe the acknowledgment before going offline.
        Assert.Null(api.Snapshot.GuestStoppedAt);
        Assert.DoesNotContain("finish", api.Calls);

        // Supplier stops pumping entirely while the recipient comes online.
        var guest = new FriendTransferService(api, false);
        guest.State.Recovery.Pause();
        PumpUntil(guest, () => api.Snapshot.GuestStoppedAt.HasValue);
        Assert.DoesNotContain("finish", api.Calls);
        // Recipient is now offline; the supplier sees its saved acknowledgment.
        supplier.PumpCloudForTest(true);
        PumpUntil(supplier, () => supplier.State.Active == null);
        Assert.Equal("completed", api.CurrentOrder.State);
        Assert.Single(api.Calls, call => call == "finish");
        Assert.True(run.EndedByUser);
    }

    [Fact]
    public void FailedUploadKeepsExactOutboxAcrossReloadAndReplaysIt()
    {
        var order = Order(); var run = Run(order); var api = new CloudServiceApi(order) { FailNextProgress = true };
        var first = new FriendTransferService(api, true, run);
        first.PumpCloudForTest(); first.PumpCloudForTest(); first.PumpCloudForTest();
        var pending = Assert.IsType<FriendDeliveryCheckpoint>(first.State.Cloud!.PendingProgress);
        Assert.False(first.CloudCanAdvance(order, run.RunId));
        var restored = new FriendTransferService(api, true, run, first.SavedJson);
        PumpUntil(restored, () => restored.CloudCanAdvance(order, run.RunId));
        Assert.Equal(2, api.Uploads.Count(p => p.Sequence == pending.Sequence));
        Assert.All(api.Uploads.Where(p => p.Sequence == pending.Sequence), upload => Assert.Equal(pending, upload));
        restored.PumpCloudForTest(); // A subsequent fresh revision may already be in flight.
        Assert.Null(restored.State.Cloud!.PendingProgress);
    }

    [Fact]
    public void LostUploadResponseIsRecoveredByReadWithoutRepeatingUpload()
    {
        var order = Order(); var run = Run(order); var api = new CloudServiceApi(order) { LoseNextProgressReply = true };
        var first = new FriendTransferService(api, true, run);
        first.PumpCloudForTest(); first.PumpCloudForTest(); first.PumpCloudForTest();
        Assert.NotNull(first.State.Cloud!.PendingProgress);
        var restored = new FriendTransferService(api, true, run, first.SavedJson);
        PumpUntil(restored, () => restored.CloudCanAdvance(order, run.RunId));
        // A fresh newer progress revision is acceptable; the uncertain old
        // revision itself must be acknowledged by GET, not blindly reissued.
        Assert.Single(api.Uploads, p => p.Sequence == 1);
        Assert.Null(restored.State.Cloud!.PendingProgress?.Sequence == 1 ? restored.State.Cloud.PendingProgress : null);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void MissingClaimOrNativeEvidenceCannotAssertDeliveryNeverStarted(bool pendingClaim, bool idleEvidence)
    {
        var order = Order(); var api = new CloudServiceApi(order); var service = new FriendTransferService(api, true);
        if (pendingClaim) service.State.Recovery.PendingClaimId = order.Id;
        service.Workflow.CanProveNotStarted = idleEvidence;
        service.StopDelivery(order);
        for (var i = 0; i < 6; i++) service.PumpCloudForTest();
        Assert.DoesNotContain("stop:not-started", api.Calls);
        Assert.Equal("active", api.CurrentOrder.State);
        Assert.NotNull(service.State.Active);
    }

    [Fact]
    public void ClaimedButProvenUnstartedDeliveryCanCloseWithoutInventedAcknowledgments()
    {
        var order = Order(); var api = new CloudServiceApi(order); var service = new FriendTransferService(api, true);
        service.State.Recovery.PendingClaimId = order.Id;
        service.StopDelivery(order);
        PumpUntil(service, () => api.CurrentOrder.State == "cancelled");
        service.PumpCloudForTest(); // Observe the POST result before the next GET.
        service.PumpCloudForTest(true);
        PumpUntil(service, () => service.State.Active == null);
        Assert.Null(api.Snapshot.HostStoppedAt); Assert.Null(api.Snapshot.GuestStoppedAt);
        Assert.DoesNotContain("finish", api.Calls);
    }

    [Fact]
    public void PausedGuestCanEndOrderClaimedSinceItsLastPresence()
    {
        var queued = Order("queued"); var api = new CloudServiceApi(queued);
        var service = new FriendTransferService(api, false);
        service.State.Recovery.Pause();
        api.Snapshot = api.Snapshot with { State = "active" };
        service.PumpCloudForTest(); service.PumpCloudForTest();
        Assert.Equal("active", service.State.Active!.State);
        Assert.True(service.CanStopDelivery(service.State.Active));
    }

    [Fact]
    public void CompletedReceiptIsArchivedOnceWhilePausedThenActiveClears()
    {
        var order = Order(); var api = new CloudServiceApi(order); var receipt = new TradeReceipt
        {
            Id = Guid.NewGuid(), Outcome = "Ended", EndedAt = DateTimeOffset.UtcNow,
            Items = [new(10155, false, JobQuantityMode.DeliverAmount, [], 200, 50, 150, [], [])],
        };
        api.Snapshot = api.Snapshot with { RunId = receipt.Id, JobId = order.Id };
        api.SetTerminal("completed", JsonConvert.SerializeObject(receipt));
        var service = new FriendTransferService(api, false);
        service.State.Recovery.Pause();
        PumpUntil(service, () => service.State.Active == null);
        service.PumpCloudForTest();
        Assert.Equal(50UL, Assert.Single(Assert.Single(service.Workflow.TradeHistory.Records).Items).Delivered);
        Assert.Equal(1, service.Workflow.ReleaseCalls);
    }

    [Fact]
    public void TerminalOrderCannotReleaseClientWhileNativeActionStillRuns()
    {
        var order = Order(); var api = new CloudServiceApi(order); api.SetTerminal("cancelled");
        var service = new FriendTransferService(api, false);
        service.Workflow.FriendWorkerIdle = false;
        service.PumpCloudForTest(); service.PumpCloudForTest();
        Assert.NotNull(service.State.Active); Assert.Equal(0, service.Workflow.ReleaseCalls);
        service.Workflow.FriendWorkerIdle = true;
        service.PumpCloudForTest(true);
        PumpUntil(service, () => service.State.Active == null);
        Assert.Equal(1, service.Workflow.ReleaseCalls);
    }

    [Fact]
    public void FailedControlRefreshImmediatelyBlocksFurtherCoordinatorWork()
    {
        var order = Order(); var run = Run(order); var api = new CloudServiceApi(order); var service = new FriendTransferService(api, true, run);
        PumpUntil(service, () => service.CloudCanAdvance(order, run.RunId));
        api.FailControl = true;
        service.PumpCloudForTest(true); service.PumpCloudForTest();
        Assert.False(service.CloudCanAdvance(order, run.RunId));
        Assert.NotNull(service.State.Active);
    }

    [Fact]
    public void LocalEndStopsNativeWorkEvenWhenStopIntentCannotBeSaved()
    {
        var order = Order(); var api = new CloudServiceApi(order); var service = new FriendTransferService(api, false) { FailSave = true };
        Assert.Throws<IOException>(() => service.StopDelivery(order));
        Assert.Equal(1, service.Workflow.StopCalls);
        Assert.DoesNotContain("stopped:reader", api.Calls);
    }
}
