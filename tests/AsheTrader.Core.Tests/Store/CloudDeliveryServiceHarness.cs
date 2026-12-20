using AsheTrader.Core.Store;
using AsheTrader.Workflow;
using Newtonsoft.Json;

namespace AsheTrader.Store;

// Production FriendDeliveryCloud.cs runs unchanged; only HTTP, persisted settings,
// the game-facing workflow, and the frame clock trigger are replaced.
internal sealed partial class FriendTransferService
{
    private readonly CloudServicePlugin plugin;
    private readonly CloudServiceApi api;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CloudServiceSettings settings;
    private bool healthy = true, armed;
    private int stopGeneration;
    private long nextStockRefresh;
    public FriendOrder[] IncomingOrders { get; private set; } = [];
    public FriendOrder[] RequestedOrders { get; private set; } = [];
    public string Status { get; private set; } = "";
    public string DeliveryWaitReason { get; private set; } = "";
    public string SavedJson { get; private set; } = "";
    public bool FailSave { get; set; }
    public CloudServiceSettings State => settings;
    public CloudServiceWorkflow Workflow => plugin.Workflow;
    public bool HasCloudOperation => cloudOperation != null;
    public bool Armed => armed;

    public FriendTransferService(CloudServiceApi api, bool supplier, CoordinatorRun? run = null, string? saved = null)
    {
        this.api = api;
        settings = saved == null ? new() { Active = api.CurrentOrder, Supplying = supplier } : JsonConvert.DeserializeObject<CloudServiceSettings>(saved)!;
        armed = settings.Recovery.CanRun;
        plugin = new() { Config = new() { Workflow = new() { PeerId = supplier ? api.CurrentOrder.HostPeer : api.CurrentOrder.GuestPeer } }, Workflow = new() { Run = run, Supplier = supplier } };
        IncomingOrders = [api.CurrentOrder]; RequestedOrders = [api.CurrentOrder];
        Save();
    }
    private StoreAccess Access() => new(1, "https://store.example/", new string('0', 64), settings.Supplying ? "publisher" : "reader");
    private void Save()
    {
        if (FailSave) { healthy = false; throw new IOException("Test persistence failure."); }
        SavedJson = JsonConvert.SerializeObject(settings);
    }
    private void SetDeliveryWait(string message) { DeliveryWaitReason = Status = message; }
    public void PumpCloudForTest(bool freshRead = false)
    {
        nextCloudPoll = 0;
        if (freshRead) cloudCheckedAt = Environment.TickCount64 - 4000;
        UpdateCloudDelivery();
    }
    public void ExpireCheckpointForTest() => nextCheckpoint = 0;
}

internal sealed class CloudServiceSettings
{
    public FriendOrder? Active { get; set; }
    public bool Supplying { get; set; }
    public bool Enabled { get; set; } = true;
    public FriendRecoveryState Recovery { get; set; } = new();
    public FriendDeliveryCloudState? Cloud { get; set; }
}
internal sealed class CloudServicePlugin
{
    public CloudServiceConfig Config { get; init; } = new();
    public CloudServiceWorkflow Workflow { get; init; } = new();
}
internal sealed class CloudServiceConfig
{
    public WorkflowSettings Workflow { get; init; } = new();
}
internal sealed class CloudServiceHistory
{
    public List<TradeReceipt> Records { get; } = [];
    public void Record(TradeReceipt receipt) { if (Records.All(r => r.Id != receipt.Id)) Records.Add(receipt); }
}
internal sealed class CloudServiceWorkflow
{
    public CoordinatorRun? Run { get; set; }
    public bool Supplier { get; set; }
    public bool FriendWorkerIdle { get; set; } = true;
    public bool StoppedLocally { get; set; }
    public bool CanProveNotStarted { get; set; } = true;
    public bool AutoStopCompletes { get; set; } = true;
    public long DeliveryJournalRevision { get; set; }
    public int StopCalls { get; private set; }
    public int ReleaseCalls { get; private set; }
    public CloudServiceHistory TradeHistory { get; } = new();
    public bool IsEndedFriendDelivery(FriendOrder order) => Supplier && Run?.FriendRequestId == order.Id && Run.EndedByUser;
    public bool CanConfirmFriendDeliveryNotStarted(FriendOrder order) => CanProveNotStarted && Run == null;
    public void StopCloudDeliveryLocally(FriendOrder order)
    {
        StopCalls++;
        if (Supplier && Run is { } run && run.FriendRequestId == order.Id && !run.EndedByUser)
        { run.EndedByUser = true; run.CompletedNormally = false; run.Step = CoordinatorStep.Finished; run.Paused = true; DeliveryJournalRevision++; }
        if (AutoStopCompletes) StoppedLocally = FriendWorkerIdle;
    }
    public void ApplyCloudDeliveryStop(FriendOrder order, FriendDeliveryControl control) => StopCloudDeliveryLocally(order);
    public FriendDeliveryStop? CloudDeliveryStop(FriendOrder order) => IsEndedFriendDelivery(order)
        ? new(Run!.RunId, order.Id, order.GuestPeer, []) : null;
    public bool CloudDeliveryLocallyStopped(FriendOrder order, FriendDeliveryControl control) => StoppedLocally && FriendWorkerIdle && control.Stop != null;
    public void ReleaseFriendDelivery()
    {
        if (!FriendWorkerIdle) throw new InvalidOperationException("Native action still running.");
        ReleaseCalls++;
    }
}

internal sealed class CloudServiceApi
{
    public FriendOrder CurrentOrder { get; private set; }
    public FriendDeliveryControl Snapshot { get; set; }
    public List<string> Calls { get; } = [];
    public List<FriendDeliveryCheckpoint> Uploads { get; } = [];
    public bool FailNextProgress { get; set; }
    public bool FailControl { get; set; }
    public bool LoseNextProgressReply { get; set; }
    public CloudServiceApi(FriendOrder order)
    { CurrentOrder = order; Snapshot = new() { OrderId = order.Id, State = order.State }; }
    public Task<FriendDeliveryControl> Control(StoreAccess access, Guid id, CancellationToken ct)
    {
        Calls.Add("get:" + access.Role);
        return FailControl ? Task.FromException<FriendDeliveryControl>(new IOException("Service unavailable.")) : Task.FromResult(Snapshot);
    }
    public Task<FriendOrder[]> Orders(StoreAccess access, CancellationToken ct)
    { Calls.Add("orders:" + access.Role); return Task.FromResult(new[] { CurrentOrder with { Control = Snapshot } }); }
    public Task<FriendOrder> Order(StoreAccess access, Guid id, CancellationToken ct)
    { Calls.Add("order:" + access.Role); return Task.FromResult(CurrentOrder with { Control = Snapshot }); }
    public Task<FriendDeliveryControl> Progress(StoreAccess access, Guid id, FriendDeliveryCheckpoint checkpoint, CancellationToken ct)
    {
        Calls.Add("progress"); Uploads.Add(checkpoint);
        if (FailNextProgress) { FailNextProgress = false; return Task.FromException<FriendDeliveryControl>(new IOException("Upload failed.")); }
        Snapshot = Snapshot with { RunId = checkpoint.RunId, JobId = checkpoint.JobId,
            Progress = new(checkpoint.Sequence, DateTimeOffset.UtcNow, checkpoint.Receipt, checkpoint.HasUncertain) };
        if (LoseNextProgressReply) { LoseNextProgressReply = false; return Task.FromException<FriendDeliveryControl>(new IOException("Reply lost.")); }
        return Task.FromResult(Snapshot);
    }
    public Task<FriendDeliveryControl> Stop(StoreAccess access, Guid id, FriendDeliveryStop? stop, CancellationToken ct, bool notStarted = false)
    {
        Calls.Add(notStarted ? "stop:not-started" : "stop:" + access.Role);
        Snapshot = Snapshot with { StopRequestedAt = Snapshot.StopRequestedAt ?? DateTimeOffset.UtcNow, StopRequestedBy = access.Role == "publisher" ? "host" : "guest" };
        if (stop != null) Snapshot = Snapshot with { Stop = stop, RunId = stop.RunId, JobId = stop.JobId };
        if (notStarted)
        { Snapshot = Snapshot with { State = "cancelled" }; CurrentOrder = CurrentOrder with { State = "cancelled" }; }
        return Task.FromResult(Snapshot);
    }
    public Task<FriendDeliveryControl> Stopped(StoreAccess access, Guid id, Guid run, Guid job, CancellationToken ct)
    {
        Calls.Add("stopped:" + access.Role);
        Snapshot = access.Role == "publisher" ? Snapshot with { HostStoppedAt = DateTimeOffset.UtcNow }
            : Snapshot with { GuestStoppedAt = DateTimeOffset.UtcNow };
        return Task.FromResult(Snapshot);
    }
    public Task<System.Text.Json.JsonElement> Finish(StoreAccess access, Guid id, string receipt, CancellationToken ct)
    {
        Calls.Add("finish");
        if (Snapshot.Stop != null && (!Snapshot.HostStoppedAt.HasValue || !Snapshot.GuestStoppedAt.HasValue))
            throw new InvalidOperationException("Both stopped acknowledgments are required.");
        Snapshot = Snapshot with { State = "completed" }; CurrentOrder = CurrentOrder with { State = "completed", Receipt = receipt };
        return Task.FromResult(System.Text.Json.JsonSerializer.SerializeToElement(new { ok = true }));
    }
    public void SetTerminal(string state, string? receipt = null)
    { Snapshot = Snapshot with { State = state }; CurrentOrder = CurrentOrder with { State = state, Receipt = receipt }; }
}
