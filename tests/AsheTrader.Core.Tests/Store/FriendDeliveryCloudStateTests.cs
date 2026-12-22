using AsheTrader.Core.Store;
using Newtonsoft.Json;

namespace AsheTrader.Core.Tests.Store;

public sealed class FriendDeliveryCloudStateTests
{
    private readonly Guid host = Guid.NewGuid(), guest = Guid.NewGuid(), run = Guid.NewGuid();
    private FriendOrder Order() => new(Guid.NewGuid(), "source", "reader", host, guest,
        new("2", "Recipient", "World"), [new(10155, "Ceruleum Tank", false, 200)],
        "active", DateTimeOffset.UtcNow, null);
    private FriendDeliveryControl Control(FriendOrder order) => new()
    {
        OrderId = order.Id, State = "active", RunId = run, JobId = order.Id,
    };
    private FriendDeliveryCheckpoint Checkpoint(FriendOrder order, long sequence = 1) => new(run, order.Id, sequence,
        JsonConvert.SerializeObject(new { Id = run, Items = new[] { new { ItemId = 10155, HighQuality = false, Delivered = 50 } } }), false);

    [Fact]
    public void EquivalentPollsCompareByValueButNeverHideProgressOrStopChanges()
    {
        var order = Order();
        var now = DateTimeOffset.UtcNow;
        var control = Control(order) with
        {
            StopRequestedAt = now, Stop = new(run, order.Id, guest, [Guid.NewGuid()]),
            Events = [new(1, now, "waiting", "guest", "Waiting")],
            Progress = new(3, now, Checkpoint(order).Receipt, false)
        };
        var poll = JsonConvert.DeserializeObject<FriendDeliveryControl>(JsonConvert.SerializeObject(control))!;
        Assert.True(control.SameSnapshot(poll));
        Assert.False(control.SameSnapshot(null));
        Assert.False(control.SameSnapshot(poll with { HostStoppedAt = now }));
        Assert.False(control.SameSnapshot(poll with { Stop = null }));
        Assert.False(control.SameSnapshot(poll with { Stop = poll.Stop! with { Commands = [Guid.NewGuid()] } }));
        Assert.False(control.SameSnapshot(poll with { Events = [poll.Events[0] with { Kind = "stopped" }] }));
        Assert.False(control.SameSnapshot(poll with { Progress = poll.Progress! with { HasUncertain = true } }));
        Assert.False(control.SameSnapshot(poll with { Progress = poll.Progress! with { Receipt = "different" } }));
    }

    [Fact]
    public void LocalStopSurvivesReloadAndAnOlderCloudRead()
    {
        var order = Order();
        var local = new FriendDeliveryCloudState { OrderId = order.Id, StopRequested = true, Sequence = 7 };
        var restored = JsonConvert.DeserializeObject<FriendDeliveryCloudState>(JsonConvert.SerializeObject(local))!;
        restored.Observe(order, Control(order), host, run);
        Assert.True(restored.StopRequested);
        Assert.Equal(7, restored.Sequence);
    }

    [Fact]
    public void CloudStopIsPersistedEvenWhenLocalIntentWasAbsent()
    {
        var order = Order();
        var local = new FriendDeliveryCloudState { OrderId = order.Id };
        local.Observe(order, Control(order) with { StopRequestedAt = DateTimeOffset.UtcNow, StopRequestedBy = "guest" }, host, run);
        var restored = JsonConvert.DeserializeObject<FriendDeliveryCloudState>(JsonConvert.SerializeObject(local))!;
        Assert.True(restored.StopRequested);
    }

    [Fact]
    public void UnboundStopCanBeObservedBeforeSupplierStarts()
    {
        var order = Order();
        var local = new FriendDeliveryCloudState { OrderId = order.Id };
        local.Observe(order, Control(order) with { RunId = null, JobId = null, StopRequestedAt = DateTimeOffset.UtcNow }, guest, null);
        Assert.True(local.StopRequested);
    }

    [Fact]
    public void CrashBeforeUploadRetainsExactOutboxPayloadAndSequence()
    {
        var order = Order();
        var pending = Checkpoint(order, 9);
        var local = new FriendDeliveryCloudState { OrderId = order.Id, Sequence = 9, PendingProgress = pending };
        var restored = JsonConvert.DeserializeObject<FriendDeliveryCloudState>(JsonConvert.SerializeObject(local))!;
        restored.Observe(order, Control(order) with { Progress = new(8, DateTimeOffset.UtcNow, "older", false) }, host, run);
        Assert.Equal(pending, restored.PendingProgress);
        Assert.Equal(9, restored.Sequence);
    }

    [Fact]
    public void LostUploadReplyIsAcknowledgedByNextReadWithoutNewRevision()
    {
        var order = Order();
        var pending = Checkpoint(order, 9);
        var local = new FriendDeliveryCloudState { OrderId = order.Id, Sequence = 9, PendingProgress = pending };
        local.Observe(order, Control(order) with { Progress = new(9, DateTimeOffset.UtcNow, pending.Receipt, pending.HasUncertain) }, host, run);
        Assert.Null(local.PendingProgress);
        Assert.Equal(9, local.Sequence);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConflictingSameRevisionCannotSilentlyDiscardOutbox(bool changeUncertainty)
    {
        var order = Order();
        var pending = Checkpoint(order, 9);
        var local = new FriendDeliveryCloudState { OrderId = order.Id, Sequence = 9, PendingProgress = pending };
        var progress = new FriendDeliveryProgress(9, DateTimeOffset.UtcNow,
            changeUncertainty ? pending.Receipt : "conflicting receipt", changeUncertainty);
        Assert.Throws<InvalidDataException>(() => local.Observe(order, Control(order) with { Progress = progress }, host, run));
        Assert.Equal(pending, local.PendingProgress);
    }

    [Fact]
    public void ForeignOrderAndForeignPeerCannotApplyStop()
    {
        var order = Order();
        var control = Control(order) with { StopRequestedAt = DateTimeOffset.UtcNow };
        var local = new FriendDeliveryCloudState { OrderId = order.Id };
        Assert.Throws<InvalidDataException>(() => local.Observe(order, control with { OrderId = Guid.NewGuid() }, host, run));
        Assert.Throws<InvalidDataException>(() => local.Observe(order, control, Guid.NewGuid(), null));
        Assert.False(local.StopRequested);
    }

    [Fact]
    public void ExistingSupplierJournalCannotBeReboundToAnotherRun()
    {
        var order = Order();
        var local = new FriendDeliveryCloudState { OrderId = order.Id };
        Assert.Throws<InvalidDataException>(() => local.Observe(order, Control(order), host, Guid.NewGuid()));
    }

    [Fact]
    public void StopManifestMustNameRecipientAndItsBoundOrderRun()
    {
        var order = Order();
        var manifest = new FriendDeliveryStop(run, order.Id, guest, [Guid.NewGuid()]);
        var control = Control(order) with { StopRequestedAt = DateTimeOffset.UtcNow, Stop = manifest };
        FriendDeliveryCloudState.Validate(order, control, guest, null);
        Assert.Throws<InvalidDataException>(() => FriendDeliveryCloudState.Validate(order, control with { Stop = manifest with { PeerId = host } }, guest, null));
        Assert.Throws<InvalidDataException>(() => FriendDeliveryCloudState.Validate(order, control with { Stop = manifest with { RunId = Guid.NewGuid() } }, guest, null));
        Assert.Throws<InvalidDataException>(() => FriendDeliveryCloudState.Validate(order, control with { Stop = manifest with { JobId = Guid.NewGuid() } }, guest, null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AcknowledgmentWithoutBoundManifestIsRejected(bool supplier)
    {
        var order = Order();
        var control = Control(order) with
        {
            StopRequestedAt = DateTimeOffset.UtcNow,
            HostStoppedAt = supplier ? DateTimeOffset.UtcNow : null,
            GuestStoppedAt = supplier ? null : DateTimeOffset.UtcNow,
        };
        Assert.Throws<InvalidDataException>(() => FriendDeliveryCloudState.Validate(order, control, host, run));
    }

    [Fact]
    public void WholeStopRequiresBoundRunBeforeAnySideCanAcknowledge()
    {
        var order = Order();
        var control = Control(order) with
        {
            StopRequestedAt = DateTimeOffset.UtcNow,
            Stop = new(run, order.Id, guest, []), HostStoppedAt = DateTimeOffset.UtcNow, GuestStoppedAt = DateTimeOffset.UtcNow,
        };
        FriendDeliveryCloudState.Validate(order, control, host, run);
        Assert.Throws<InvalidDataException>(() => FriendDeliveryCloudState.Validate(order, control with { RunId = null, JobId = null }, host, run));
    }

    [Fact]
    public void TerminalOrderStillRetainsStopAndConfirmedCheckpoint()
    {
        var order = Order();
        var pending = Checkpoint(order);
        var local = new FriendDeliveryCloudState { OrderId = order.Id, PendingProgress = pending };
        local.Observe(order, Control(order) with
        {
            State = "completed", StopRequestedAt = DateTimeOffset.UtcNow,
            Stop = new(run, order.Id, guest, []), HostStoppedAt = DateTimeOffset.UtcNow, GuestStoppedAt = DateTimeOffset.UtcNow,
            Progress = new(1, DateTimeOffset.UtcNow, pending.Receipt, false),
        }, host, run);
        Assert.True(local.StopRequested);
        Assert.Null(local.PendingProgress);
    }

    [Fact]
    public void OversizedHistoryAndManifestAreRejectedBeforeApplyingIntent()
    {
        var order = Order();
        var control = Control(order) with { StopRequestedAt = DateTimeOffset.UtcNow };
        var local = new FriendDeliveryCloudState { OrderId = order.Id };
        Assert.Throws<InvalidDataException>(() => local.Observe(order, control with
        {
            Events = Enumerable.Range(1, 41).Select(i => new FriendDeliveryEvent(i, DateTimeOffset.UtcNow, "working", "host", "Step")).ToArray(),
        }, host, run));
        Assert.Throws<InvalidDataException>(() => local.Observe(order, control with
        {
            Stop = new(run, order.Id, guest, Enumerable.Range(1, 33).Select(_ => Guid.NewGuid()).ToArray()),
        }, host, run));
        Assert.False(local.StopRequested);
    }
}
